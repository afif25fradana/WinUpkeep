namespace WinUpkeep.Tests.Ipc;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using WinUpkeep;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Ipc;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class PipeServerTests
{
    [Fact]
    public async Task RunWinGetBatchElevatedAsync_NullPackages_ThrowsArgumentNullException()
    {
        var server = new PipeServer((_, _, _) => throw new InvalidOperationException("Should not spawn worker."));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            server.RunWinGetBatchElevatedAsync(null!));
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_PreCancelledToken_ThrowsOperationCanceledWithoutSpawning()
    {
        bool spawned = false;
        var server = new PipeServer((_, _, _) =>
        {
            spawned = true;
            throw new InvalidOperationException("Should not spawn worker.");
        });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")], ct: cts.Token));
        Assert.False(spawned);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_EmptyPackages_ReturnsEmptyDictionaryWithoutSpawning()
    {
        bool spawned = false;
        var server = new PipeServer((_, _, _) =>
        {
            spawned = true;
            throw new InvalidOperationException("Should not spawn worker.");
        });

        var result = await server.RunWinGetBatchElevatedAsync(Array.Empty<PackageItem>());

        Assert.Empty(result);
        Assert.False(spawned);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_ExceedsMaxBatchTargets_ThrowsArgumentOutOfRangeWithoutSpawning()
    {
        bool spawned = false;
        var server = new PipeServer((_, _, _) =>
        {
            spawned = true;
            throw new InvalidOperationException("Should not spawn worker.");
        });

        var oversized = Enumerable.Range(0, IpcProtocolDefaults.MaxBatchTargets + 1)
            .Select(i => TestData.WinGet($"Pkg.{i}"))
            .ToList();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            server.RunWinGetBatchElevatedAsync(oversized));
        Assert.False(spawned);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_NonWinGetOrInvalidId_ThrowsArgumentExceptionWithoutSpawning()
    {
        bool spawned = false;
        var server = new PipeServer((_, _, _) =>
        {
            spawned = true;
            throw new InvalidOperationException("Should not spawn worker.");
        });

        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.RunWinGetBatchElevatedAsync([TestData.Npm("typescript")]));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.RunWinGetBatchElevatedAsync([TestData.WinGet("   ")]));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.RunWinGetBatchElevatedAsync([null!]));
        Assert.False(spawned);
    }

    [Fact]
    public void CreateWorkerStartInfo_ConfiguresRunasHiddenShellExecuteWithArgumentList()
    {
        var pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
        const string token = "mock-token-abcdefghijklmnopqrstuvwxyz0123456";

        var psi = PipeServer.CreateWorkerStartInfo(@"C:\Apps\WinUpkeep.exe", pipeName, token);

        Assert.Equal(@"C:\Apps\WinUpkeep.exe", psi.FileName);
        Assert.Equal(Environment.SystemDirectory, psi.WorkingDirectory);
        Assert.True(psi.UseShellExecute);
        Assert.Equal("runas", psi.Verb);
        Assert.Equal(ProcessWindowStyle.Hidden, psi.WindowStyle);
        Assert.Equal(["--elevated-worker", "--pipe-name", pipeName, "--auth-token", token], psi.ArgumentList);
    }

    [Fact]
    public void CreateWorkerStartInfo_WhenExecutableIsDotnetHost_PrependsEntryAssemblyBeforeElevatedWorker()
    {
        var pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
        const string token = "mock-token-abcdefghijklmnopqrstuvwxyz0123456";

        var psi = PipeServer.CreateWorkerStartInfo(@"C:\Program Files\dotnet\dotnet.exe", pipeName, token);

        Assert.Equal(6, psi.ArgumentList.Count);
        Assert.EndsWith(".dll", psi.ArgumentList[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["--elevated-worker", "--pipe-name", pipeName, "--auth-token", token], psi.ArgumentList.Skip(1));

        var explicitPsi = PipeServer.CreateWorkerStartInfo(
            @"C:\Program Files\dotnet\dotnet.exe",
            pipeName,
            token,
            @"C:\Apps\WinUpkeep.dll");
        Assert.Equal(
            [@"C:\Apps\WinUpkeep.dll", "--elevated-worker", "--pipe-name", pipeName, "--auth-token", token],
            explicitPsi.ArgumentList);

        Assert.Throws<InvalidOperationException>(() =>
            PipeServer.CreateWorkerStartInfo(@"C:\Program Files\dotnet\dotnet.exe", pipeName, token, "   "));
    }

    [Fact]
    public void IpcProtocolDefaults_RegexesRejectTrailingNewlines()
    {
        const string validPipe = "WinUpkeep-0123456789abcdef0123456789abcdef";
        const string validToken = "mock-token-abcdefghijklmnopqrstuvwxyz0123456";

        Assert.Matches(IpcProtocolDefaults.PipeNameRegex, validPipe);
        Assert.DoesNotMatch(IpcProtocolDefaults.PipeNameRegex, validPipe + "\n");
        Assert.Matches(IpcProtocolDefaults.AuthTokenRegex, validToken);
        Assert.DoesNotMatch(IpcProtocolDefaults.AuthTokenRegex, validToken + "\n");
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_UacCancelled1223_LogsReportsAndSettlesEveryPackageCancelled()
    {
        var server = new PipeServer((_, _, _) => throw new Win32Exception(1223));
        var log = new CollectingProgress<OperationLogEvent>();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var packages = new[] { TestData.WinGet("Git.Git"), TestData.WinGet("Microsoft.PowerToys") };

        var results = await server.RunWinGetBatchElevatedAsync(packages, log, statuses);

        Assert.Equal(2, results.Count);
        Assert.Equal(PackageStatus.Cancelled, results["git.git"].Status);
        Assert.Equal(PackageStatus.Cancelled, results["MICROSOFT.POWERTOYS"].Status);
        Assert.All(results.Values, r =>
        {
            Assert.Equal(-1, r.ExitCode);
            Assert.Contains("Elevation cancelled by user.", r.ErrorMessage);
        });

        var entry = Assert.Single(log.Items);
        Assert.True(entry.IsError);
        Assert.Contains("Elevation cancelled by user.", entry.Message);

        Assert.Equal(2, statuses.Items.Count);
        Assert.All(statuses.Items, s => Assert.Equal(PackageStatus.Cancelled, s.Status));
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_PrematureWorkerExitBeforeConnect_ThrowsInvalidOperationWithExitCodeAndDisposesHandle()
    {
        var handle = new TrackingDisposable();
        var server = new PipeServer((_, _, _) =>
            new PipeServer.LaunchedWorkerProcess(_ => Task.FromResult(73), handle));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));

        Assert.Contains("73", ex.Message);
        Assert.True(handle.Disposed);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_UacTimeout_ThrowsTimeoutException()
    {
        var handle = new TrackingDisposable();
        var server = new PipeServer(
            (_, _, _) => new PipeServer.LaunchedWorkerProcess(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            }, handle),
            uacTimeout: TimeSpan.FromMilliseconds(60));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));
        Assert.True(handle.Disposed);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_CancelledDuringUacWait_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        var workerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new TrackingDisposable();

        var server = new PipeServer((_, _, _) =>
        {
            workerStarted.TrySetResult();
            return new PipeServer.LaunchedWorkerProcess(async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return 0;
            }, handle);
        });

        var runTask = server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")], ct: cts.Token);
        await workerStarted.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);
        Assert.True(handle.Disposed);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_InvalidAuthToken_FailsClosedWithoutLeakingToken()
    {
        Task<int>? clientTask = null;
        string? capturedExpectedToken = null;

        var server = new PipeServer((exePath, pipeName, authToken) =>
        {
            Assert.False(string.IsNullOrWhiteSpace(exePath));
            Assert.Matches(IpcProtocolDefaults.PipeNameRegex, pipeName);
            Assert.Matches(IpcProtocolDefaults.AuthTokenRegex, authToken);
            capturedExpectedToken = authToken;

            clientTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                await client.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, "wrong-token-000000000000000000000000"));
                return 0;
            });

            return new PipeServer.LaunchedWorkerProcess(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            });
        });

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));

            Assert.Contains("authentication failed", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(capturedExpectedToken!, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (clientTask is not null)
            {
                await clientTask;
            }
        }
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_WrongFirstMessageOrHandshakeEofOrTimeout_FailsClosed()
    {
        // 1. Wrong first message
        Task<int>? wrongMsgTask = null;
        var wrongMsgServer = new PipeServer((_, pipeName, _) =>
        {
            wrongMsgTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                await client.WriteAsync(new CancelRequestMessage());
                return 0;
            });
            return new PipeServer.LaunchedWorkerProcess(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            });
        });

        try
        {
            var wrongMsgEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                wrongMsgServer.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));
            Assert.Contains("Unexpected message", wrongMsgEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (wrongMsgTask is not null)
            {
                await wrongMsgTask;
            }
        }

        // 2. Handshake EOF
        Task<int>? eofTask = null;
        var eofServer = new PipeServer((_, pipeName, _) =>
        {
            eofTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                return 0;
            });
            return new PipeServer.LaunchedWorkerProcess(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            });
        });

        try
        {
            var eofEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                eofServer.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));
            Assert.Contains("closed the pipe", eofEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (eofTask is not null)
            {
                await eofTask;
            }
        }

        // 3. Handshake timeout
        var holdOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int>? timeoutTask = null;
        var timeoutServer = new PipeServer(
            (_, pipeName, _) =>
            {
                timeoutTask = Task.Run(async () =>
                {
                    await using var client = new PipeClient(pipeName);
                    await client.ConnectAsync(TimeSpan.FromSeconds(5));
                    await holdOpen.Task;
                    return 0;
                });
                return new PipeServer.LaunchedWorkerProcess(async ct =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return 0;
                });
            },
            handshakeTimeout: TimeSpan.FromMilliseconds(60));

        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                timeoutServer.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));
        }
        finally
        {
            holdOpen.TrySetResult();
            if (timeoutTask is not null)
            {
                await timeoutTask;
            }
        }
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_EndToEndWithElevatedWorkerHandler_StreamsLogsStatusesAndNormalizesResults()
    {
        var fakeRunner = new FakeProcessRunner((_, args) =>
            args.Contains("Bad.App")
                ? new ProcessResult(1, "", "failed line")
                : new ProcessResult(0, "upgraded line", ""));
        var workerHandler = new ElevatedWorkerHandler(new WinGetExecutionService(fakeRunner));

        Task<int>? workerTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            workerTask = Task.Run(() => workerHandler.RunFromArgsAsync(
                ["--elevated-worker", "--pipe-name", pipeName, "--auth-token", authToken]));
            return new PipeServer.LaunchedWorkerProcess(async ct => await workerTask!.WaitAsync(ct));
        });

        var log = new CollectingProgress<OperationLogEvent>();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var packages = new[] { TestData.WinGet("Git.Git"), TestData.WinGet("Bad.App") };

        var results = await server.RunWinGetBatchElevatedAsync(packages, log, statuses);
        Assert.Equal(0, await workerTask!);

        Assert.Equal(PackageStatus.Success, results["git.git"].Status);
        Assert.Equal(PackageStatus.Failed, results["BAD.APP"].Status);

        Assert.Contains(log.Items, e => e.PackageId == "Git.Git" && e.Message == "upgraded line" && !e.IsError);
        Assert.Contains(log.Items, e => e.PackageId == "Bad.App" && e.Message == "failed line" && e.IsError);

        Assert.Contains(statuses.Items, s => s.PackageId == "Git.Git" && s.Status == PackageStatus.Installing);
        Assert.Contains(statuses.Items, s => s.PackageId == "Git.Git" && s.Status == PackageStatus.Success);
        Assert.Contains(statuses.Items, s => s.PackageId == "Bad.App" && s.Status == PackageStatus.Failed);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_WorkerReturns0x8A15007D_PropagatesUserScopeRequiredStatusAndExitCode()
    {
        const int userScopeExitCode = unchecked((int)0x8A15007D);
        var fakeRunner = new FakeProcessRunner((_, args) =>
            args.Contains("Spotify.Spotify")
                ? new ProcessResult(userScopeExitCode, "", "Cannot install per-user package when elevated")
                : new ProcessResult(0, "upgraded", ""));
        var workerHandler = new ElevatedWorkerHandler(new WinGetExecutionService(fakeRunner));

        Task<int>? workerTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            workerTask = Task.Run(() => workerHandler.RunFromArgsAsync(
                ["--elevated-worker", "--pipe-name", pipeName, "--auth-token", authToken]));
            return new PipeServer.LaunchedWorkerProcess(async ct => await workerTask!.WaitAsync(ct));
        });

        var log = new CollectingProgress<OperationLogEvent>();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var packages = new[] { TestData.WinGet("Git.Git"), TestData.WinGet("Spotify.Spotify") };

        var results = await server.RunWinGetBatchElevatedAsync(packages, log, statuses);
        Assert.Equal(0, await workerTask!);

        Assert.Equal(PackageStatus.Success, results["Git.Git"].Status);
        var spotifyResult = results["Spotify.Spotify"];
        Assert.Equal(PackageStatus.UserScopeRequired, spotifyResult.Status);
        Assert.Equal(userScopeExitCode, spotifyResult.ExitCode);
        Assert.Equal("Requires non-admin run (0x8A15007D).", spotifyResult.ErrorMessage);

        Assert.Contains(statuses.Items, s =>
            s.PackageId == "Spotify.Spotify" &&
            s.Status == PackageStatus.UserScopeRequired &&
            s.Error == "Requires non-admin run (0x8A15007D).");
        Assert.Contains(log.Items, e =>
            !e.IsError &&
            e.PackageId == "Spotify.Spotify" &&
            e.Message == "WinGet package Spotify.Spotify requires standard-user execution (0x8A15007D).");
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_MidBatchCancel_SendsCancelRequestAndReturnsSettledResults()
    {
        using var cts = new CancellationTokenSource();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exec = new BlockingOrFastWinGetService(firstStarted);
        var workerHandler = new ElevatedWorkerHandler(exec);

        Task<int>? workerTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            workerTask = Task.Run(() => workerHandler.RunFromArgsAsync(
                ["--elevated-worker", "--pipe-name", pipeName, "--auth-token", authToken]));
            return new PipeServer.LaunchedWorkerProcess(async ct => await workerTask!.WaitAsync(ct));
        });

        var log = new CollectingProgress<OperationLogEvent>();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var runTask = server.RunWinGetBatchElevatedAsync(
            [TestData.WinGet("First.Pkg"), TestData.WinGet("Second.Pkg")],
            log,
            statuses,
            ct: cts.Token);

        await firstStarted.Task;
        cts.Cancel();

        var results = await runTask;
        Assert.Equal(0, await workerTask!);
        Assert.Equal(PackageStatus.Cancelled, results["First.Pkg"].Status);
        Assert.Equal(PackageStatus.Cancelled, results["Second.Pkg"].Status);
        Assert.Contains(statuses.Items, s => s.PackageId == "First.Pkg" && s.Status == PackageStatus.Installing);
        Assert.Contains(statuses.Items, s => s.PackageId == "First.Pkg" && s.Status == PackageStatus.Cancelled);
        Assert.Contains(statuses.Items, s => s.PackageId == "Second.Pkg" && s.Status == PackageStatus.Cancelled);
        Assert.DoesNotContain(log.Items, e => e.IsError && e.Message.Contains("grace period", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_CancelGraceTimeoutElapsed_ReturnsSettledResultsWithoutHanging()
    {
        using var cts = new CancellationTokenSource();
        var releaseClient = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batchReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int>? clientTask = null;

        var server = new PipeServer(
            (_, pipeName, authToken) =>
            {
                clientTask = Task.Run(async () =>
                {
                    await using var client = new PipeClient(pipeName);
                    await client.ConnectAsync(TimeSpan.FromSeconds(5));
                    await client.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                    Assert.IsType<RunBatchMessage>(await client.ReadAsync());
                    await client.WriteAsync(new StatusUpdateMessage("Pkg.A", PackageStatus.Success, 0));
                    batchReceived.TrySetResult();
                    await releaseClient.Task;
                    return 0;
                });

                return new PipeServer.LaunchedWorkerProcess(async ct =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return 0;
                });
            },
            cancelGraceTimeout: TimeSpan.FromMilliseconds(80));

        try
        {
            var log = new CollectingProgress<OperationLogEvent>();
            var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
            var runTask = server.RunWinGetBatchElevatedAsync(
                [TestData.WinGet("Pkg.A"), TestData.WinGet("Pkg.B")],
                log,
                statuses,
                ct: cts.Token);

            await batchReceived.Task;
            cts.Cancel();

            var results = await runTask;
            Assert.Equal(PackageStatus.Success, results["Pkg.A"].Status);
            Assert.Equal(PackageStatus.Cancelled, results["Pkg.B"].Status);
            Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("grace period", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(statuses.Items, s => s.PackageId == "Pkg.B" && s.Status == PackageStatus.Cancelled);
        }
        finally
        {
            releaseClient.TrySetResult();
            if (clientTask is not null)
            {
                await clientTask;
            }
        }
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_MissingResultAndPrematureEof_UsesTrackedOutcomesAndFailsUnsettledLoudly()
    {
        // 1. BatchResult omits Pkg.A (has tracked outcome) and Pkg.B (no outcome)
        Task<int>? omitClientTask = null;
        var omitServer = new PipeServer((_, pipeName, authToken) =>
        {
            omitClientTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                await client.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                Assert.IsType<RunBatchMessage>(await client.ReadAsync());
                await client.WriteAsync(new StatusUpdateMessage("Pkg.A", PackageStatus.Success, 0));
                await client.WriteAsync(new BatchResultMessage(new Dictionary<string, UpgradeResult>(), FatalError: "Partial fatal"));
                return 0;
            });
            return new PipeServer.LaunchedWorkerProcess(async ct => await omitClientTask!);
        });

        var log1 = new CollectingProgress<OperationLogEvent>();
        var statuses1 = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var results1 = await omitServer.RunWinGetBatchElevatedAsync(
            [TestData.WinGet("Pkg.A"), TestData.WinGet("Pkg.B")],
            log1,
            statuses1);
        await omitClientTask!;

        Assert.Equal(PackageStatus.Success, results1["Pkg.A"].Status);
        Assert.Equal(PackageStatus.Failed, results1["Pkg.B"].Status);
        Assert.Contains(log1.Items, e => e.IsError && e.Message.Contains("Partial fatal"));
        Assert.Contains(log1.Items, e => e.IsError && e.PackageId == "Pkg.B");
        Assert.Contains(statuses1.Items, s => s.PackageId == "Pkg.B" && s.Status == PackageStatus.Failed);

        // 2. Premature EOF before BatchResultMessage
        Task<int>? eofClientTask = null;
        var eofServer = new PipeServer((_, pipeName, authToken) =>
        {
            eofClientTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                await client.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                Assert.IsType<RunBatchMessage>(await client.ReadAsync());
                await client.WriteAsync(new StatusUpdateMessage("Pkg.A", PackageStatus.Success, 0));
                return 0;
            });
            return new PipeServer.LaunchedWorkerProcess(async ct => await eofClientTask!);
        });

        var log2 = new CollectingProgress<OperationLogEvent>();
        var statuses2 = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var results2 = await eofServer.RunWinGetBatchElevatedAsync(
            [TestData.WinGet("Pkg.A"), TestData.WinGet("Pkg.B")],
            log2,
            statuses2);
        await eofClientTask!;

        Assert.Equal(PackageStatus.Success, results2["Pkg.A"].Status);
        Assert.Equal(PackageStatus.Failed, results2["Pkg.B"].Status);
        Assert.Contains(log2.Items, e => e.IsError && e.Message.Contains("disconnected", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(statuses2.Items, s => s.PackageId == "Pkg.B" && s.Status == PackageStatus.Failed);
    }

    [Fact]
    public async Task ProgramMain_ElevatedWorkerMode_ConnectsAndCompletesHandshake()
    {
        var pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
        const string token = "mock-token-abcdefghijklmnopqrstuvwxyz0123456";

        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User!;
        security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));

        await using var pipeServer = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            0,
            0,
            security);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var connectTask = pipeServer.WaitForConnectionAsync(cts.Token);
        var mainTask = Task.Run(() => Program.Main(
            ["--elevated-worker", "--pipe-name", pipeName, "--auth-token", token]));

        var winner = await Task.WhenAny(connectTask, mainTask);
        if (winner == mainTask)
        {
            Assert.Equal(0, await mainTask);
            Assert.Fail("Program.Main exited before connecting to the named pipe.");
        }

        await connectTask;
        await using var channel = new NdjsonPipeChannel(pipeServer, leaveOpen: true);
        var auth = Assert.IsType<AuthMessage>(await channel.ReadAsync(cts.Token));
        Assert.Equal(token, auth.Token);

        await channel.WriteAsync(new CancelRequestMessage(), cts.Token);
        var result = Assert.IsType<BatchResultMessage>(await channel.ReadAsync(cts.Token));
        Assert.True(result.WasCancelled);

        Assert.Equal(0, await mainTask.WaitAsync(cts.Token));
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_PipeSecurityDacl_AllowsCurrentUserOnly()
    {
        var currentUserSid = WindowsIdentity.GetCurrent().User!;
        AuthorizationRuleCollection? rules = null;
        Task<int>? clientTask = null;

        var server = new PipeServer((_, pipeName, authToken) =>
        {
            clientTask = Task.Run(async () =>
            {
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000);
                rules = PipesAclExtensions.GetAccessControl(client).GetAccessRules(true, true, typeof(SecurityIdentifier));
                await using var channel = new NdjsonPipeChannel(client, leaveOpen: true);
                await channel.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                Assert.IsType<RunBatchMessage>(await channel.ReadAsync());
                await channel.WriteAsync(new BatchResultMessage(new Dictionary<string, UpgradeResult>
                {
                    ["Git.Git"] = new UpgradeResult(PackageStatus.Success, 0)
                }));
                return 0;
            });
            return new PipeServer.LaunchedWorkerProcess(async ct => await clientTask!);
        });

        await server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]);
        await clientTask!;

        Assert.NotNull(rules);
        var accessRules = rules!.Cast<PipeAccessRule>().ToList();
        Assert.Single(accessRules);
        Assert.Equal(currentUserSid, accessRules[0].IdentityReference);
        Assert.Equal(AccessControlType.Allow, accessRules[0].AccessControlType);
        Assert.Equal(PipeAccessRights.FullControl, accessRules[0].PipeAccessRights);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_StatusUpdateInstallingThenPrematureEof_SettlesAsFailed()
    {
        Task<int>? clientTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            clientTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                await client.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                Assert.IsType<RunBatchMessage>(await client.ReadAsync());
                await client.WriteAsync(new StatusUpdateMessage("Pkg.A", PackageStatus.Installing));
                return 0;
            });
            return new PipeServer.LaunchedWorkerProcess(async ct => await clientTask!);
        });

        var log = new CollectingProgress<OperationLogEvent>();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();
        var results = await server.RunWinGetBatchElevatedAsync([TestData.WinGet("Pkg.A")], log, statuses);
        await clientTask!;

        Assert.Equal(PackageStatus.Failed, results["Pkg.A"].Status);
        Assert.Contains(statuses.Items, s => s.PackageId == "Pkg.A" && s.Status == PackageStatus.Installing);
        Assert.Contains(statuses.Items, s => s.PackageId == "Pkg.A" && s.Status == PackageStatus.Failed);
    }

    [Theory]
    [InlineData(null, "WinUpkeep-0123456789abcdef0123456789abcdef", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("", "WinUpkeep-0123456789abcdef0123456789abcdef", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("   ", "WinUpkeep-0123456789abcdef0123456789abcdef", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData(@"C:\Apps\WinUpkeep.exe", null, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData(@"C:\Apps\WinUpkeep.exe", "", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData(@"C:\Apps\WinUpkeep.exe", "   ", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData(@"C:\Apps\WinUpkeep.exe", "WinUpkeep-0123456789abcdef0123456789abcdef", null)]
    [InlineData(@"C:\Apps\WinUpkeep.exe", "WinUpkeep-0123456789abcdef0123456789abcdef", "")]
    [InlineData(@"C:\Apps\WinUpkeep.exe", "WinUpkeep-0123456789abcdef0123456789abcdef", "   ")]
    public void CreateWorkerStartInfo_NullOrWhitespaceArgs_ThrowsArgumentException(
        string? executablePath,
        string? pipeName,
        string? authToken)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            PipeServer.CreateWorkerStartInfo(executablePath!, pipeName!, authToken!));
    }

    [Fact]
    public void Constructor_NullStarterOrNonPositiveTimeouts_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new PipeServer(null!));

        PipeServer.WorkerProcessStarter starter = (_, _, _) => throw new InvalidOperationException();

        Assert.Throws<ArgumentOutOfRangeException>(() => new PipeServer(starter, uacTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PipeServer(starter, uacTimeout: TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PipeServer(starter, handshakeTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PipeServer(starter, handshakeTimeout: TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PipeServer(starter, cancelGraceTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PipeServer(starter, cancelGraceTimeout: TimeSpan.FromMilliseconds(-1)));
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_UnsupportedProtocolVersion_FailsClosed()
    {
        Task<int>? clientTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            clientTask = Task.Run(async () =>
            {
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000);
                var badAuth = Encoding.UTF8.GetBytes($"{{\"type\":\"auth\",\"protocolVersion\":99,\"token\":\"{authToken}\"}}\n");
                await client.WriteAsync(badAuth);
                await client.FlushAsync();
                return 0;
            });

            return new PipeServer.LaunchedWorkerProcess(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            });
        });

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
                server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));

            Assert.Contains("protocol version", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (clientTask is not null)
            {
                await clientTask;
            }
        }
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_UnexpectedMidBatchIpcMessage_ThrowsInvalidDataException()
    {
        Task<int>? clientTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            clientTask = Task.Run(async () =>
            {
                await using var client = new PipeClient(pipeName);
                await client.ConnectAsync(TimeSpan.FromSeconds(5));
                await client.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                Assert.IsType<RunBatchMessage>(await client.ReadAsync());
                await client.WriteAsync(new CancelRequestMessage());
                return 0;
            });

            return new PipeServer.LaunchedWorkerProcess(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            });
        });

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
                server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")]));

            Assert.Contains("Unexpected IPC message", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (clientTask is not null)
            {
                await clientTask;
            }
        }
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_MidStreamTruncatedFrameDisconnect_LogsDisconnectAndSettlesAsFailed()
    {
        Task<int>? clientTask = null;
        var server = new PipeServer((_, pipeName, authToken) =>
        {
            clientTask = Task.Run(async () =>
            {
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000);
                await using (var channel = new NdjsonPipeChannel(client, leaveOpen: true))
                {
                    await channel.WriteAsync(new AuthMessage(IpcProtocolDefaults.ProtocolVersion, authToken));
                    Assert.IsType<RunBatchMessage>(await channel.ReadAsync());
                }

                // Write a partial NDJSON frame without newline and close to trigger EndOfStreamException (an IOException).
                var partial = Encoding.UTF8.GetBytes("{\"type\":\"logEvent\"");
                await client.WriteAsync(partial);
                await client.FlushAsync();
                return 0;
            });

            return new PipeServer.LaunchedWorkerProcess(async ct => await clientTask!);
        });

        var log = new CollectingProgress<OperationLogEvent>();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();

        var results = await server.RunWinGetBatchElevatedAsync([TestData.WinGet("Git.Git")], log, statuses);
        await clientTask!;

        Assert.Equal(PackageStatus.Failed, results["Git.Git"].Status);
        Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("disconnected unexpectedly:", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(statuses.Items, s => s.PackageId == "Git.Git" && s.Status == PackageStatus.Failed);
    }

    private sealed class TrackingDisposable : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class BlockingOrFastWinGetService(TaskCompletionSource firstStarted) : IPackageExecutionService
    {
        public PackageSource Source => PackageSource.WinGet;

        public async Task<UpgradeResult> UpgradePackageAsync(
            PackageItem package,
            bool interactive = false,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default)
        {
            firstStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new UpgradeResult(PackageStatus.Success, 0);
        }
    }
}
