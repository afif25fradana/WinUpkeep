namespace WinUpkeep.Ipc;

using System.IO;
using System.Threading.Channels;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;

public sealed class ElevatedWorkerHandler
{
    private const int OutboundChannelCapacity = 4096;
    private static readonly Lock FatalLogLock = new();

    private readonly IPackageExecutionService _executionService;
    private readonly string _fatalLogPath;

    public ElevatedWorkerHandler(IPackageExecutionService executionService)
        : this(executionService, null)
    {
    }

    internal ElevatedWorkerHandler(IPackageExecutionService executionService, string? fatalLogPath)
    {
        _executionService = executionService ?? throw new ArgumentNullException(nameof(executionService));
        _fatalLogPath = string.IsNullOrWhiteSpace(fatalLogPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinUpkeep",
                "worker-fatal.log")
            : fatalLogPath;
    }

    public async Task<int> RunFromArgsAsync(string[] args, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? pipeName = null;
        string? authToken = null;

        try
        {
            if (!TryParseArgs(args, out pipeName, out authToken, out var parseError))
            {
                WriteFatalLog(parseError, authToken);
                return 1;
            }

            await using var client = new PipeClient(pipeName!);
            await client.ConnectAsync(IpcProtocolDefaults.ConnectTimeout, ct).ConfigureAwait(false);
            return await RunAsync(client.Channel, authToken!, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteFatalLog($"Elevated worker aborted: {ex.GetType().Name}: {ex.Message}", authToken);
            return 1;
        }
    }

    public async Task<int> RunAsync(NdjsonPipeChannel channel, string authToken, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (string.IsNullOrEmpty(authToken) || !IpcProtocolDefaults.AuthTokenRegex.IsMatch(authToken))
        {
            WriteFatalLog("Invalid IPC authentication token.", authToken);
            return 1;
        }

        RunBatchMessage? runBatch;
        try
        {
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeCts.CancelAfter(IpcProtocolDefaults.HandshakeTimeout);

            await channel.WriteAsync(
                new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken),
                handshakeCts.Token).ConfigureAwait(false);

            var firstMessage = await channel.ReadAsync(handshakeCts.Token).ConfigureAwait(false);
            if (firstMessage is CancelRequestMessage)
            {
                await channel.WriteAsync(
                    new BatchResultMessage(new Dictionary<string, UpgradeResult>(), WasCancelled: true),
                    ct).ConfigureAwait(false);
                return 0;
            }

            if (firstMessage is not RunBatchMessage batch)
            {
                WriteFatalLog(
                    firstMessage is null
                        ? "IPC handshake failed: pipe closed before receiving RunBatch."
                        : $"IPC handshake failed: unexpected message type '{firstMessage.GetType().Name}'.",
                    authToken);
                return 1;
            }

            runBatch = batch;
        }
        catch (Exception ex)
        {
            WriteFatalLog($"IPC handshake failed: {ex.GetType().Name}: {ex.Message}", authToken);
            return 1;
        }

        return await ExecuteBatchAsync(channel, runBatch, authToken, ct).ConfigureAwait(false);
    }

    private async Task<int> ExecuteBatchAsync(
        NdjsonPipeChannel channel,
        RunBatchMessage runBatch,
        string authToken,
        CancellationToken ct)
    {
        using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(connectionCts.Token);

        var outbound = Channel.CreateBounded<IpcMessage>(new BoundedChannelOptions(OutboundChannelCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        long droppedLogCount = 0;
        bool batchResultSending = false;

        var writerPumpTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var msg in outbound.Reader.ReadAllAsync(connectionCts.Token).ConfigureAwait(false))
                {
                    if (msg is BatchResultMessage)
                    {
                        Volatile.Write(ref batchResultSending, true);
                    }

                    await channel.WriteAsync(msg, connectionCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                batchCts.Cancel();
                connectionCts.Cancel();
                outbound.Writer.TryComplete(ex);
                throw;
            }
        }, CancellationToken.None);

        var readerLoopTask = Task.Run(async () =>
        {
            try
            {
                while (!connectionCts.IsCancellationRequested)
                {
                    var incoming = await channel.ReadAsync(connectionCts.Token).ConfigureAwait(false);
                    if (incoming is null)
                    {
                        batchCts.Cancel();
                        break;
                    }

                    if (incoming is CancelRequestMessage)
                    {
                        batchCts.Cancel();
                    }
                }
            }
            catch (OperationCanceledException) when (connectionCts.IsCancellationRequested)
            {
                // Expected during clean shutdown after writerPumpTask finishes.
            }
            catch (Exception ex) when ((ex is IOException or ObjectDisposedException) &&
                                       (Volatile.Read(ref batchResultSending) || connectionCts.IsCancellationRequested))
            {
                // Expected if the server closes the pipe immediately after receiving BatchResultMessage.
            }
            catch (Exception ex)
            {
                WriteFatalLog($"IPC reader loop failed: {ex.GetType().Name}: {ex.Message}", authToken);
                batchCts.Cancel();
            }
        }, CancellationToken.None);

        ValueTask QueueRequiredAsync(IpcMessage msg) =>
            outbound.Writer.WriteAsync(msg, connectionCts.Token);

        void TryFlushDroppedSummaryNonBlocking()
        {
            var dropped = Interlocked.Exchange(ref droppedLogCount, 0);
            if (dropped > 0)
            {
                if (!outbound.Writer.TryWrite(new LogEventMessage(
                    DateTime.UtcNow,
                    string.Empty,
                    $"Dropped {dropped} log line(s) due to IPC backpressure.",
                    IsError: true)))
                {
                    Interlocked.Add(ref droppedLogCount, dropped);
                }
            }
        }

        async ValueTask FlushDroppedSummaryRequiredAsync()
        {
            var dropped = Interlocked.Exchange(ref droppedLogCount, 0);
            if (dropped > 0)
            {
                await QueueRequiredAsync(new LogEventMessage(
                    DateTime.UtcNow,
                    string.Empty,
                    $"Dropped {dropped} log line(s) due to IPC backpressure.",
                    IsError: true)).ConfigureAwait(false);
            }
        }

        var progress = new ActionProgress<OperationLogEvent>(evt =>
        {
            TryFlushDroppedSummaryNonBlocking();
            if (!outbound.Writer.TryWrite(new LogEventMessage(evt.TimestampUtc, evt.PackageId, evt.Message, evt.IsError)))
            {
                Interlocked.Increment(ref droppedLogCount);
            }
        });

        var results = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = runBatch.Targets;
        bool writerAwaited = false;

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                if (batchCts.IsCancellationRequested)
                {
                    SettleRemainingCancelled(targets, i, seenIds, results, out var cancelledStatuses);
                    foreach (var status in cancelledStatuses)
                    {
                        await QueueRequiredAsync(status).ConfigureAwait(false);
                    }

                    break;
                }

                var target = targets[i];
                if (!seenIds.Add(target.Id))
                {
                    await QueueRequiredAsync(new LogEventMessage(
                        DateTime.UtcNow,
                        target.Id,
                        $"Skipping duplicate target '{target.Id}' in batch.",
                        IsError: true)).ConfigureAwait(false);
                    continue;
                }

                if (!WinGetExecutionService.IsValidPackageId(target.Id))
                {
                    bool isTruncated = target.Id.EndsWith('…') || target.Id.EndsWith("...");
                    var status = isTruncated ? PackageStatus.ManualUpgradeRequired : PackageStatus.Failed;
                    var msg = isTruncated
                        ? $"Package ID '{target.Id}' is truncated with an ellipsis. Manual upgrade required."
                        : $"Invalid package identifier '{target.Id}'.";

                    await QueueRequiredAsync(new LogEventMessage(DateTime.UtcNow, target.Id, msg, IsError: true)).ConfigureAwait(false);
                    results[target.Id] = new UpgradeResult(status, -1, msg);
                    await QueueRequiredAsync(new StatusUpdateMessage(target.Id, status, -1, msg)).ConfigureAwait(false);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(target.SourceName) && !WinGetExecutionService.IsValidSourceName(target.SourceName))
                {
                    var msg = $"Invalid source name '{target.SourceName}'.";
                    await QueueRequiredAsync(new LogEventMessage(DateTime.UtcNow, target.Id, msg, IsError: true)).ConfigureAwait(false);
                    results[target.Id] = new UpgradeResult(PackageStatus.Failed, -1, msg);
                    await QueueRequiredAsync(new StatusUpdateMessage(target.Id, PackageStatus.Failed, -1, msg)).ConfigureAwait(false);
                    continue;
                }

                await QueueRequiredAsync(new StatusUpdateMessage(target.Id, PackageStatus.Installing)).ConfigureAwait(false);

                var pkg = new PackageItem(
                    PackageSource.WinGet,
                    target.Id,
                    string.IsNullOrEmpty(target.Name) ? target.Id : target.Name,
                    target.InstalledVersion,
                    target.AvailableVersion,
                    SourceName: target.SourceName);

                UpgradeResult result;
                try
                {
                    result = await _executionService.UpgradePackageAsync(
                        pkg,
                        interactive: false,
                        progress: progress,
                        ct: batchCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (batchCts.IsCancellationRequested)
                {
                    result = new UpgradeResult(PackageStatus.Cancelled, -1, "Operation cancelled by user.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !connectionCts.IsCancellationRequested)
                {
                    await QueueRequiredAsync(new LogEventMessage(
                        DateTime.UtcNow,
                        target.Id,
                        $"Package execution failed: {ex.Message}",
                        IsError: true)).ConfigureAwait(false);
                    result = new UpgradeResult(PackageStatus.Failed, -1, ex.Message);
                }

                await FlushDroppedSummaryRequiredAsync().ConfigureAwait(false);
                results[target.Id] = result;
                await QueueRequiredAsync(new StatusUpdateMessage(
                    target.Id,
                    result.Status,
                    result.ExitCode,
                    result.ErrorMessage)).ConfigureAwait(false);
            }

            bool wasCancelled = batchCts.IsCancellationRequested ||
                                results.Values.Any(r => r.Status == PackageStatus.Cancelled);

            await FlushDroppedSummaryRequiredAsync().ConfigureAwait(false);
            await QueueRequiredAsync(new BatchResultMessage(results, WasCancelled: wasCancelled)).ConfigureAwait(false);

            outbound.Writer.Complete();
            writerAwaited = true;
            await writerPumpTask.ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            WriteFatalLog($"Elevated batch execution aborted: {ex.GetType().Name}: {ex.Message}", authToken);
            return 1;
        }
        finally
        {
            outbound.Writer.TryComplete();
            if (!writerAwaited)
            {
                try
                {
                    await writerPumpTask.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Already unwinding failure path; exception observed.
                }
            }

            // Cancel connectionCts after writerPumpTask finishes and before awaiting readerLoopTask
            // so the worker exits cleanly even if the server keeps the pipe open.
            connectionCts.Cancel();
            try
            {
                await readerLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static void SettleRemainingCancelled(
        IReadOnlyList<BatchPackageTarget> targets,
        int startIndex,
        HashSet<string> seenIds,
        Dictionary<string, UpgradeResult> results,
        out List<StatusUpdateMessage> statusUpdates)
    {
        statusUpdates = [];
        for (int j = startIndex; j < targets.Count; j++)
        {
            var rem = targets[j];
            if (!seenIds.Add(rem.Id))
            {
                continue;
            }

            const string cancelMessage = "Operation cancelled by user.";
            results[rem.Id] = new UpgradeResult(PackageStatus.Cancelled, -1, cancelMessage);
            statusUpdates.Add(new StatusUpdateMessage(rem.Id, PackageStatus.Cancelled, -1, cancelMessage));
        }
    }

    private static bool TryParseArgs(
        string[] args,
        out string? pipeName,
        out string? authToken,
        out string error)
    {
        pipeName = null;
        authToken = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--elevated-worker":
                    break;

                case "--pipe-name":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --pipe-name.";
                        return false;
                    }

                    pipeName = args[++i];
                    break;

                case "--auth-token":
                    if (i + 1 >= args.Length)
                    {
                        error = "Missing value for --auth-token.";
                        return false;
                    }

                    authToken = args[++i];
                    break;

                default:
                    error = $"Unrecognized worker argument at index {i}.";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(pipeName) || !IpcProtocolDefaults.PipeNameRegex.IsMatch(pipeName))
        {
            error = "Missing or invalid --pipe-name argument.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(authToken) || !IpcProtocolDefaults.AuthTokenRegex.IsMatch(authToken))
        {
            error = "Missing or invalid --auth-token argument.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal void WriteFatalLog(string message, string? authToken)
    {
        try
        {
            var sanitized = !string.IsNullOrEmpty(authToken)
                ? message.Replace(authToken, "<REDACTED>", StringComparison.Ordinal)
                : message;

            var dir = Path.GetDirectoryName(_fatalLogPath);
            var line = $"[{DateTime.UtcNow:O}] {sanitized}{Environment.NewLine}";

            lock (FatalLogLock)
            {
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.AppendAllText(_fatalLogPath, line);
            }
        }
        catch (Exception)
        {
            // Fatal log is best-effort diagnostics on pre-pipe failures.
        }
    }

    private sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
