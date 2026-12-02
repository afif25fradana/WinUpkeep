namespace WinUpkeep.Ipc;

using System.Buffers.Text;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class PipeServer : IElevatedExecutionService
{
    private static readonly TimeSpan DefaultUacTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan DefaultCancelGraceTimeout = TimeSpan.FromSeconds(5);

    private readonly WorkerProcessStarter _workerStarter;
    private readonly TimeSpan _uacTimeout;
    private readonly TimeSpan _handshakeTimeout;
    private readonly TimeSpan _cancelGraceTimeout;

    internal sealed record LaunchedWorkerProcess(
        Func<CancellationToken, Task<int>> WaitForExitAsync,
        IDisposable? Handle = null) : IDisposable
    {
        public void Dispose() => Handle?.Dispose();
    }

    internal delegate LaunchedWorkerProcess WorkerProcessStarter(
        string executablePath,
        string pipeName,
        string authToken);

    public PipeServer()
        : this(StartElevatedWorkerProcess)
    {
    }

    internal PipeServer(
        WorkerProcessStarter workerStarter,
        TimeSpan? uacTimeout = null,
        TimeSpan? handshakeTimeout = null,
        TimeSpan? cancelGraceTimeout = null)
    {
        _workerStarter = workerStarter ?? throw new ArgumentNullException(nameof(workerStarter));
        _uacTimeout = ValidateTimeout(uacTimeout ?? DefaultUacTimeout, nameof(uacTimeout));
        _handshakeTimeout = ValidateTimeout(handshakeTimeout ?? IpcProtocolDefaults.HandshakeTimeout, nameof(handshakeTimeout));
        _cancelGraceTimeout = ValidateTimeout(cancelGraceTimeout ?? DefaultCancelGraceTimeout, nameof(cancelGraceTimeout));
    }

    public async Task<IReadOnlyDictionary<string, UpgradeResult>> RunWinGetBatchElevatedAsync(
        IReadOnlyList<PackageItem> packages,
        IProgress<OperationLogEvent>? progress = null,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ct.ThrowIfCancellationRequested();

        if (packages.Count == 0)
        {
            return new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
        }

        if (packages.Count > IpcProtocolDefaults.MaxBatchTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(packages),
                $"Elevated batch cannot exceed {IpcProtocolDefaults.MaxBatchTargets} packages.");
        }

        foreach (var pkg in packages)
        {
            if (pkg is null || pkg.Source != PackageSource.WinGet || string.IsNullOrWhiteSpace(pkg.Id))
            {
                throw new ArgumentException(
                    "Elevated batches only accept non-null WinGet packages with non-empty IDs.",
                    nameof(packages));
            }
        }

        SecurityIdentifier currentUserSid;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            currentUserSid = identity.User
                ?? throw new InvalidOperationException("Current Windows user SID is unavailable.");
        }

        string pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
        string authToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

        var pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(currentUserSid, PipeAccessRights.FullControl, AccessControlType.Allow));

        // Omit PipeOptions.CurrentUserOnly so split-token UAC (Medium GUI -> High worker) works with explicit PipeSecurity.
        await using var pipeServer = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity);

        string exePath = Environment.ProcessPath is { Length: > 0 } p && !string.IsNullOrWhiteSpace(p)
            ? p
            : throw new InvalidOperationException("Current executable path is unavailable.");

        LaunchedWorkerProcess worker;
        try
        {
            worker = _workerStarter(exePath, pipeName, authToken);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            const string uacCancelledMessage = "Elevation cancelled by user.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, uacCancelledMessage, IsError: true));

            var cancelledResults = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
            var cancelResult = new UpgradeResult(PackageStatus.Cancelled, -1, uacCancelledMessage);
            foreach (var pkg in packages)
            {
                cancelledResults[pkg.Id] = cancelResult;
                statusProgress?.Report((pkg.Id, cancelResult.Status, cancelResult.ErrorMessage));
            }

            return cancelledResults;
        }

        using var workerLifetime = worker;

        await WaitForWorkerConnectionAsync(pipeServer, worker, ct).ConfigureAwait(false);

        await using var channel = new NdjsonPipeChannel(pipeServer, leaveOpen: true);
        await AuthenticateWorkerAsync(channel, authToken, ct).ConfigureAwait(false);

        var targets = packages
            .Select(p => new BatchPackageTarget(
                p.Id,
                p.Name,
                p.InstalledVersion,
                p.AvailableVersion,
                p.SourceName))
            .ToList();

        await channel.WriteAsync(new RunBatchMessage(targets), ct).ConfigureAwait(false);

        return await ReadAndSettleBatchAsync(channel, packages, progress, statusProgress, ct).ConfigureAwait(false);
    }

    internal static ProcessStartInfo CreateWorkerStartInfo(
        string executablePath,
        string pipeName,
        string authToken,
        string? entryAssemblyPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(authToken);

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (string.Equals(Path.GetFileNameWithoutExtension(executablePath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string? appDll = entryAssemblyPath ?? GetEntryAssemblyLocation();
            if (string.IsNullOrWhiteSpace(appDll))
            {
                throw new InvalidOperationException("Cannot launch elevated worker via dotnet host without an entry assembly path.");
            }

            psi.ArgumentList.Add(appDll);
        }

        psi.ArgumentList.Add("--elevated-worker");
        psi.ArgumentList.Add("--pipe-name");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--auth-token");
        psi.ArgumentList.Add(authToken);
        return psi;
    }

    [UnconditionalSuppressMessage(
        "SingleFile",
        "IL3000:Avoid accessing Assembly file path when publishing as a single file",
        Justification = "Only invoked when launched via the dotnet CLI host; single-file apphost uses Environment.ProcessPath directly.")]
    private static string? GetEntryAssemblyLocation() => Assembly.GetEntryAssembly()?.Location;

    private static LaunchedWorkerProcess StartElevatedWorkerProcess(
        string executablePath,
        string pipeName,
        string authToken)
    {
        var psi = CreateWorkerStartInfo(executablePath, pipeName, authToken);
        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start elevated worker process.");

        return new LaunchedWorkerProcess(
            async cancelToken =>
            {
                await process.WaitForExitAsync(cancelToken).ConfigureAwait(false);
                return process.ExitCode;
            },
            process);
    }

    private async Task WaitForWorkerConnectionAsync(
        NamedPipeServerStream pipeServer,
        LaunchedWorkerProcess worker,
        CancellationToken ct)
    {
        using var uacTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        uacTimeoutCts.CancelAfter(_uacTimeout);

        using var connectRaceCts = CancellationTokenSource.CreateLinkedTokenSource(uacTimeoutCts.Token);

        Task connectTask = pipeServer.WaitForConnectionAsync(connectRaceCts.Token);
        Task<int> exitTask = worker.WaitForExitAsync(connectRaceCts.Token);

        try
        {
            Task winner = await Task.WhenAny(connectTask, exitTask).ConfigureAwait(false);
            await connectRaceCts.CancelAsync().ConfigureAwait(false);

            if (winner == connectTask)
            {
                ObserveTask(exitTask);
                try
                {
                    await connectTask.ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (uacTimeoutCts.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"Timed out waiting for the elevated worker to connect after {_uacTimeout.TotalSeconds:0.#}s.");
                }
            }

            ObserveTask(connectTask);
            int exitCode;
            try
            {
                exitCode = await exitTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (uacTimeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Timed out waiting for the elevated worker to connect after {_uacTimeout.TotalSeconds:0.#}s.");
            }

            throw new InvalidOperationException(
                $"Elevated worker exited prematurely with exit code {exitCode} before connecting.");
        }
        finally
        {
            await connectRaceCts.CancelAsync().ConfigureAwait(false);
            ObserveTask(connectTask);
            ObserveTask(exitTask);
        }
    }

    private async Task AuthenticateWorkerAsync(
        NdjsonPipeChannel channel,
        string expectedAuthToken,
        CancellationToken ct)
    {
        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(_handshakeTimeout);

        IpcMessage? firstMessage;
        try
        {
            firstMessage = await channel.ReadAsync(handshakeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && handshakeCts.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Timed out waiting for elevated worker handshake after {_handshakeTimeout.TotalSeconds:0.#}s.");
        }

        if (firstMessage is null)
        {
            throw new InvalidOperationException("Elevated worker closed the pipe before completing authentication.");
        }

        if (firstMessage is not AuthMessage auth)
        {
            throw new InvalidOperationException(
                $"Unexpected message '{firstMessage.GetType().Name}' received during IPC handshake.");
        }

        if (auth.ProtocolVersion != IpcProtocolDefaults.ProtocolVersion)
        {
            throw new InvalidOperationException(
                $"Unsupported elevated worker protocol version '{auth.ProtocolVersion}'.");
        }

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedAuthToken);
        byte[] actualBytes = Encoding.UTF8.GetBytes(auth.Token);
        if (!CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
        {
            throw new InvalidOperationException("Elevated worker IPC authentication failed.");
        }
    }

    private async Task<IReadOnlyDictionary<string, UpgradeResult>> ReadAndSettleBatchAsync(
        NdjsonPipeChannel channel,
        IReadOnlyList<PackageItem> packages,
        IProgress<OperationLogEvent>? progress,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress,
        CancellationToken ct)
    {
        var trackedOutcomes = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
        BatchResultMessage? batchResult = null;
        bool readTimedOutAfterCancel = false;
        string? disconnectMessage = null;

        using var readCts = new CancellationTokenSource();
        Task sendCancelTask = Task.CompletedTask;
        var cancelRegistration = ct.Register(() =>
        {
            readCts.CancelAfter(_cancelGraceTimeout);
            sendCancelTask = SendCancelBestEffortAsync(channel, readCts.Token);
        });

        try
        {
            while (true)
            {
                IpcMessage? message;
                try
                {
                    message = await channel.ReadAsync(readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (readCts.IsCancellationRequested)
                {
                    readTimedOutAfterCancel = true;
                    break;
                }
                catch (EndOfStreamException ex)
                {
                    disconnectMessage = ex.Message;
                    break;
                }
                catch (IOException ex)
                {
                    disconnectMessage = ex.Message;
                    break;
                }

                if (message is null)
                {
                    break;
                }

                switch (message)
                {
                    case LogEventMessage logMsg:
                        progress?.Report(new OperationLogEvent(
                            logMsg.TimestampUtc,
                            logMsg.PackageId,
                            logMsg.Message,
                            logMsg.IsError));
                        break;

                    case StatusUpdateMessage statusMsg:
                        if (statusMsg.Status != PackageStatus.Installing)
                        {
                            trackedOutcomes[statusMsg.PackageId] = new UpgradeResult(
                                statusMsg.Status,
                                statusMsg.ExitCode ?? -1,
                                statusMsg.ErrorMessage);
                        }

                        statusProgress?.Report((
                            statusMsg.PackageId,
                            statusMsg.Status,
                            statusMsg.ErrorMessage));
                        break;

                    case BatchResultMessage resultMsg:
                        batchResult = resultMsg;
                        break;

                    default:
                        throw new InvalidDataException(
                            $"Unexpected IPC message '{message.GetType().Name}' from elevated worker.");
                }

                if (batchResult is not null)
                {
                    break;
                }
            }
        }
        finally
        {
            await cancelRegistration.DisposeAsync().ConfigureAwait(false);
            await sendCancelTask.ConfigureAwait(false);
        }

        return SettleResults(
            packages,
            trackedOutcomes,
            batchResult,
            ct.IsCancellationRequested,
            readTimedOutAfterCancel,
            disconnectMessage,
            progress,
            statusProgress);
    }

    private static IReadOnlyDictionary<string, UpgradeResult> SettleResults(
        IReadOnlyList<PackageItem> packages,
        Dictionary<string, UpgradeResult> trackedOutcomes,
        BatchResultMessage? batchResult,
        bool cancellationRequested,
        bool readTimedOutAfterCancel,
        string? disconnectMessage,
        IProgress<OperationLogEvent>? progress,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress)
    {
        var finalResults = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);

        if (batchResult is not null)
        {
            if (!string.IsNullOrWhiteSpace(batchResult.FatalError))
            {
                progress?.Report(new OperationLogEvent(
                    DateTime.UtcNow,
                    string.Empty,
                    batchResult.FatalError,
                    IsError: true));
            }

            foreach (var (id, upgradeResult) in batchResult.Results)
            {
                finalResults[id] = upgradeResult;
            }
        }
        else if (!cancellationRequested)
        {
            string eofLog = string.IsNullOrWhiteSpace(disconnectMessage)
                ? "Elevated worker disconnected unexpectedly before sending batch results."
                : $"Elevated worker disconnected unexpectedly: {disconnectMessage}";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, eofLog, IsError: true));
        }
        else if (readTimedOutAfterCancel)
        {
            progress?.Report(new OperationLogEvent(
                DateTime.UtcNow,
                string.Empty,
                "Elevated worker did not finish cancellation within the grace period.",
                IsError: true));
        }

        foreach (var pkg in packages)
        {
            if (finalResults.ContainsKey(pkg.Id))
            {
                continue;
            }

            UpgradeResult fallback;
            if (trackedOutcomes.TryGetValue(pkg.Id, out var tracked))
            {
                fallback = tracked;
            }
            else if (cancellationRequested || batchResult?.WasCancelled == true)
            {
                const string cancelMsg = "Operation cancelled by user.";
                fallback = new UpgradeResult(PackageStatus.Cancelled, -1, cancelMsg);
                statusProgress?.Report((pkg.Id, fallback.Status, fallback.ErrorMessage));
            }
            else
            {
                string missingMsg = batchResult is not null
                    ? "Elevated worker omitted a result for this package."
                    : "Elevated worker disconnected before reporting a result for this package.";
                fallback = new UpgradeResult(PackageStatus.Failed, -1, missingMsg);
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, pkg.Id, missingMsg, IsError: true));
                statusProgress?.Report((pkg.Id, fallback.Status, fallback.ErrorMessage));
            }

            finalResults[pkg.Id] = fallback;
        }

        return finalResults;
    }

    private static async Task SendCancelBestEffortAsync(NdjsonPipeChannel channel, CancellationToken graceCt)
    {
        try
        {
            await channel.WriteAsync(new CancelRequestMessage(), graceCt).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort cancellation signal; pipe may already be closed or grace window expired.
        }
    }

    private static void ObserveTask(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static TimeSpan ValidateTimeout(TimeSpan timeout, string paramName)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, "Timeout must be positive.");
        }

        return timeout;
    }
}
