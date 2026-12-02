namespace WinUpkeep.Tests.Ipc;

using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Ipc;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class ElevatedWorkerHandlerTests
{
    private const string TestToken = "test-auth-token-0000000000000001";

    private static (NdjsonPipeChannel Server, NdjsonPipeChannel Worker, System.IO.Pipelines.Pipe ServerToWorker, System.IO.Pipelines.Pipe WorkerToServer) CreateDuplexRig()
    {
        var serverToWorker = new System.IO.Pipelines.Pipe();
        var workerToServer = new System.IO.Pipelines.Pipe();

        var serverChannel = new NdjsonPipeChannel(
            workerToServer.Reader.AsStream(),
            serverToWorker.Writer.AsStream(),
            leaveOpen: false);

        var workerChannel = new NdjsonPipeChannel(
            serverToWorker.Reader.AsStream(),
            workerToServer.Writer.AsStream(),
            leaveOpen: false);

        return (serverChannel, workerChannel, serverToWorker, workerToServer);
    }

    private static async Task<List<IpcMessage>> DrainUntilBatchResultAsync(NdjsonPipeChannel server, CancellationToken ct)
    {
        var received = new List<IpcMessage>();
        while (await server.ReadAsync(ct) is { } msg)
        {
            received.Add(msg);
            if (msg is BatchResultMessage)
            {
                break;
            }
        }

        return received;
    }

    [Fact]
    public async Task RunAsync_HappyPathAndStreamingOrder_EmitsAuthInstallingLogsStatusAndBatchResult()
    {
        var (server, worker, s2w, w2s) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var fakeRunner = new FakeProcessRunner((_, _) =>
            new ProcessResult(0, "Downloading Git\nInstalling Git", "Minor stderr notice"));
        var handler = new ElevatedWorkerHandler(new WinGetExecutionService(fakeRunner));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        var auth = Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        Assert.Equal(IpcProtocolDefaults.ProtocolVersion, auth.ProtocolVersion);
        Assert.Equal(TestToken, auth.Token);

        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("Git.Git", "Git", "2.40.0", "2.42.0", "winget")
        ]), cts.Token);

        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        await s2w.Writer.CompleteAsync();
        await w2s.Writer.CompleteAsync();

        Assert.Equal(0, await workerTask);

        int installingIdx = messages.FindIndex(m => m is StatusUpdateMessage { PackageId: "Git.Git", Status: PackageStatus.Installing });
        int stdoutIdx = messages.FindIndex(m => m is LogEventMessage { PackageId: "Git.Git", Message: "Downloading Git", IsError: false });
        int stderrIdx = messages.FindIndex(m => m is LogEventMessage { PackageId: "Git.Git", Message: "Minor stderr notice", IsError: true });
        int successIdx = messages.FindIndex(m => m is StatusUpdateMessage { PackageId: "Git.Git", Status: PackageStatus.Success, ExitCode: 0 });
        int batchResultIdx = messages.FindIndex(m => m is BatchResultMessage);

        Assert.True(installingIdx >= 0);
        Assert.True(stdoutIdx > installingIdx);
        Assert.True(stderrIdx > installingIdx);
        Assert.True(successIdx > stdoutIdx && successIdx > stderrIdx);
        Assert.True(batchResultIdx > successIdx);

        var batchResult = Assert.IsType<BatchResultMessage>(messages[batchResultIdx]);
        Assert.False(batchResult.WasCancelled);
        Assert.Equal(PackageStatus.Success, batchResult.Results["Git.Git"].Status);
    }

    [Fact]
    public async Task RunAsync_ServerKeepsPipeOpenAfterBatchResult_ExitsZeroWithoutHanging()
    {
        var (server, worker, _, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var fakeService = new FakePackageExecutionService(PackageSource.WinGet);
        var handler = new ElevatedWorkerHandler(fakeService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("Git.Git", "Git", "1.0", "2.0", "winget")
        ]), cts.Token);

        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        Assert.Contains(messages, m => m is BatchResultMessage);

        // Intentionally do NOT close server write pipe before awaiting workerTask.
        var completed = await Task.WhenAny(workerTask, Task.Delay(TimeSpan.FromSeconds(2), cts.Token));
        Assert.Same(workerTask, completed);
        Assert.Equal(0, await workerTask);
    }

    [Fact]
    public async Task RunAsync_HandshakePrematureEof_ExitsOneWithZeroPackagesExecuted()
    {
        var (server, worker, s2w, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var fakeService = new FakePackageExecutionService(PackageSource.WinGet);
        var handler = new ElevatedWorkerHandler(fakeService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await s2w.Writer.CompleteAsync();

        Assert.Equal(1, await workerTask);
        Assert.Empty(fakeService.Invocations);
    }

    [Fact]
    public async Task RunAsync_CancelRequestBeforeRunBatch_FlushesCancelledBatchResultAndExitsZero()
    {
        var (server, worker, _, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var fakeService = new FakePackageExecutionService(PackageSource.WinGet);
        var handler = new ElevatedWorkerHandler(fakeService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new CancelRequestMessage(), cts.Token);

        var result = Assert.IsType<BatchResultMessage>(await server.ReadAsync(cts.Token));
        Assert.True(result.WasCancelled);
        Assert.Empty(result.Results);
        Assert.Equal(0, await workerTask);
        Assert.Empty(fakeService.Invocations);
    }

    [Fact]
    public async Task RunAsync_MidBatchCancelRequest_CancelsActiveAndSettlesRemainingAsCancelled()
    {
        var (server, worker, _, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingService = new BlockingExecutionService(started);
        var handler = new ElevatedWorkerHandler(blockingService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("First.Pkg", "First", "1.0", "2.0", "winget"),
            new BatchPackageTarget("Second.Pkg", "Second", "1.0", "2.0", "winget")
        ]), cts.Token);

        await started.Task.WaitAsync(cts.Token);
        await server.WriteAsync(new CancelRequestMessage(), cts.Token);

        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        Assert.Equal(0, await workerTask);

        var batchResult = Assert.IsType<BatchResultMessage>(messages.Last());
        Assert.True(batchResult.WasCancelled);
        Assert.Equal(PackageStatus.Cancelled, batchResult.Results["First.Pkg"].Status);
        Assert.Equal(PackageStatus.Cancelled, batchResult.Results["Second.Pkg"].Status);
        Assert.Contains(messages, m => m is StatusUpdateMessage { PackageId: "Second.Pkg", Status: PackageStatus.Cancelled });
        Assert.Single(blockingService.StartedIds);
    }

    [Fact]
    public async Task RunAsync_ValidationDuplicateIdAndInteractiveExitCode_EnforcesGuardsAndPreservesPrimaryStatus()
    {
        var (server, worker, _, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        const int wingetManualCode = unchecked((int)0x8A150114);
        var fakeRunner = new FakeProcessRunner((_, args) =>
        {
            if (args.Contains("Needs.Interactive"))
            {
                return new ProcessResult(wingetManualCode, "", "Interactive required");
            }

            return new ProcessResult(0, "Upgraded", "");
        });

        var handler = new ElevatedWorkerHandler(new WinGetExecutionService(fakeRunner));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("--all", "--all", "1.0", "2.0", "winget"),
            new BatchPackageTarget("bad id", "bad id", "1.0", "2.0", "winget"),
            new BatchPackageTarget("Truncated…", "Truncated…", "1.0", "2.0", "winget"),
            new BatchPackageTarget("BadSource.Pkg", "BadSource", "1.0", "2.0", "-badSource"),
            new BatchPackageTarget("Valid.Pkg", "Valid", "1.0", "2.0", "winget"),
            new BatchPackageTarget("valid.pkg", "Valid Dup", "1.0", "2.0", "winget"),
            new BatchPackageTarget("Needs.Interactive", "Needs Interactive", "1.0", "2.0", "winget")
        ]), cts.Token);

        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        Assert.Equal(0, await workerTask);

        // Only Valid.Pkg and Needs.Interactive should invoke FakeProcessRunner.
        Assert.Equal(2, fakeRunner.Invocations.Count);
        Assert.Contains(fakeRunner.Invocations, inv => inv.Arguments.Contains("Valid.Pkg"));
        Assert.Contains(fakeRunner.Invocations, inv => inv.Arguments.Contains("Needs.Interactive"));

        var dupStatuses = messages
            .OfType<StatusUpdateMessage>()
            .Where(s => string.Equals(s.PackageId, "valid.pkg", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(2, dupStatuses.Count); // Installing + Success for primary "Valid.Pkg" ONLY; zero for duplicate.

        Assert.Contains(messages.OfType<LogEventMessage>(), l =>
            string.Equals(l.PackageId, "valid.pkg", StringComparison.OrdinalIgnoreCase) &&
            l.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase));

        var batchResult = Assert.IsType<BatchResultMessage>(messages.Last());
        Assert.Equal(PackageStatus.Failed, batchResult.Results["--all"].Status);
        Assert.Equal(PackageStatus.Failed, batchResult.Results["bad id"].Status);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, batchResult.Results["Truncated…"].Status);
        Assert.Equal(PackageStatus.Failed, batchResult.Results["BadSource.Pkg"].Status);
        Assert.Equal(PackageStatus.Success, batchResult.Results["Valid.Pkg"].Status);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, batchResult.Results["Needs.Interactive"].Status);
        Assert.Equal(wingetManualCode, batchResult.Results["Needs.Interactive"].ExitCode);
    }

    [Fact]
    public async Task RunAsync_BackpressureOverflowOver4096Logs_DoesNotDeadlockAndEmitsOverflowWarning()
    {
        var (server, worker, _, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var floodCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var floodService = new LogFloodExecutionService(8000, floodCompleted);
        var handler = new ElevatedWorkerHandler(floodService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("Flood.Pkg", "Flood", "1.0", "2.0", "winget")
        ]), cts.Token);

        await floodCompleted.Task.WaitAsync(cts.Token);

        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        Assert.Equal(0, await workerTask);

        Assert.Contains(messages.OfType<StatusUpdateMessage>(), s => s.PackageId == "Flood.Pkg" && s.Status == PackageStatus.Success);
        Assert.Contains(messages.OfType<LogEventMessage>(), l => l.IsError && l.Message.Contains("Dropped", StringComparison.OrdinalIgnoreCase));
        var batchResult = Assert.IsType<BatchResultMessage>(messages.Last());
        Assert.Equal(PackageStatus.Success, batchResult.Results["Flood.Pkg"].Status);
    }

    [Fact]
    public async Task RunAsync_BrokenPipeMidPackage_CancelsBatchTokenImmediately()
    {
        var (server, worker, s2w, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingService = new BlockingExecutionService(started, cancelledSignal);
        var handler = new ElevatedWorkerHandler(blockingService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("First.Pkg", "First", "1.0", "2.0", "winget")
        ]), cts.Token);

        await started.Task.WaitAsync(cts.Token);
        await s2w.Writer.CompleteAsync();

        await cancelledSignal.Task.WaitAsync(TimeSpan.FromSeconds(2), cts.Token);
        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        await workerTask;
        Assert.Contains(messages, m => m is BatchResultMessage { WasCancelled: true });
    }

    [Fact]
    public async Task NamedPipeLoopback_PipeClientAndElevatedWorkerHandler_ExecutesEndToEndWithoutUac()
    {
        var pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Current Windows user SID unavailable.");
        security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));

        await using var pipeServer = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 0,
            outBufferSize: 0,
            security);

        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, "Loopback OK", ""));
        var handler = new ElevatedWorkerHandler(new WinGetExecutionService(fakeRunner));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var waitTask = pipeServer.WaitForConnectionAsync(cts.Token);
        var workerTask = handler.RunFromArgsAsync(
            ["--elevated-worker", "--pipe-name", pipeName, "--auth-token", TestToken],
            cts.Token);

        await waitTask;
        await using var serverChannel = new NdjsonPipeChannel(pipeServer, leaveOpen: true);

        var auth = Assert.IsType<AuthMessage>(await serverChannel.ReadAsync(cts.Token));
        Assert.Equal(TestToken, auth.Token);

        await serverChannel.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("Git.Git", "Git", "2.40.0", "2.42.0", "winget")
        ]), cts.Token);

        var messages = await DrainUntilBatchResultAsync(serverChannel, cts.Token);
        Assert.Equal(0, await workerTask);

        var result = Assert.IsType<BatchResultMessage>(messages.Last());
        Assert.Equal(PackageStatus.Success, result.Results["Git.Git"].Status);
        Assert.Contains(messages.OfType<LogEventMessage>(), l => l.Message == "Loopback OK");
    }

    [Theory]
    [InlineData("--elevated-worker", "--pipe-name", @"..\evil", "--auth-token", TestToken)]
    [InlineData("--elevated-worker", "--pipe-name", "WinUpkeep-0123456789abcdef0123456789abcdef")]
    [InlineData("--elevated-worker", "--pipe-name", "WinUpkeep-0123456789abcdef0123456789abcdef", "--auth-token", "short")]
    public async Task RunFromArgsAsync_InvalidArguments_ReturnsOneAndRedactsTokenFromFatalLog(params string[] args)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinUpkeepTests-" + Guid.NewGuid().ToString("N"));
        var fatalLogPath = Path.Combine(tempDir, "worker-fatal.log");
        try
        {
            var handler = new ElevatedWorkerHandler(new FakePackageExecutionService(PackageSource.WinGet), fatalLogPath);
            var exitCode = await handler.RunFromArgsAsync(args);

            Assert.Equal(1, exitCode);
            Assert.True(File.Exists(fatalLogPath));
            var logContent = await File.ReadAllTextAsync(fatalLogPath);
            Assert.DoesNotContain(TestToken, logContent, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RunFromArgsAsync_ConnectAborted_ReturnsOneAndRedactsTokenFromFatalLog()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinUpkeepTests-" + Guid.NewGuid().ToString("N"));
        var fatalLogPath = Path.Combine(tempDir, "worker-fatal.log");
        try
        {
            var handler = new ElevatedWorkerHandler(new FakePackageExecutionService(PackageSource.WinGet), fatalLogPath);
            using var cancelledCts = new CancellationTokenSource();
            cancelledCts.Cancel();

            var pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
            var exitCode = await handler.RunFromArgsAsync(
                ["--elevated-worker", "--pipe-name", pipeName, "--auth-token", TestToken],
                cancelledCts.Token);

            Assert.Equal(1, exitCode);
            Assert.True(File.Exists(fatalLogPath));
            var logContent = await File.ReadAllTextAsync(fatalLogPath);
            Assert.DoesNotContain(TestToken, logContent, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RunAsync_DiagnosticLogUnderFullOutboundChannel_IsQueuedNotDropped()
    {
        var serverToWorker = new System.IO.Pipelines.Pipe();
        var workerToServer = new System.IO.Pipelines.Pipe(
            new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));

        await using var server = new NdjsonPipeChannel(
            workerToServer.Reader.AsStream(),
            serverToWorker.Writer.AsStream(),
            leaveOpen: false);
        await using var worker = new NdjsonPipeChannel(
            serverToWorker.Reader.AsStream(),
            workerToServer.Writer.AsStream(),
            leaveOpen: false);

        var floodCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var throwsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ElevatedWorkerHandler(new FloodThenThrowExecutionService(5000, floodCompleted, throwsEntered));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("Flood.Pkg", "Flood", "1.0", "2.0", "winget"),
            new BatchPackageTarget("Throws.Pkg", "Throws", "1.0", "2.0", "winget")
        ]), cts.Token);

        await floodCompleted.Task.WaitAsync(cts.Token);

        // Drain 3 frames one by one so FlushDroppedSummary, Flood.Pkg final status, and Throws.Pkg Installing
        // each take the newly freed slot while outbound stays at full capacity (4096).
        var preMessages = new List<IpcMessage>();
        for (int i = 0; i < 3; i++)
        {
            var msg = await server.ReadAsync(cts.Token);
            Assert.NotNull(msg);
            preMessages.Add(msg);
        }

        await throwsEntered.Task.WaitAsync(cts.Token);

        var remaining = await DrainUntilBatchResultAsync(server, cts.Token);
        var allMessages = preMessages.Concat(remaining).ToList();

        Assert.Equal(0, await workerTask);
        Assert.Contains(allMessages.OfType<LogEventMessage>(), l =>
            l.PackageId == "Throws.Pkg" &&
            l.IsError &&
            l.Message.Contains("Simulated package failure", StringComparison.Ordinal));

        var batchResult = Assert.IsType<BatchResultMessage>(allMessages.Last());
        Assert.Equal(PackageStatus.Failed, batchResult.Results["Throws.Pkg"].Status);
    }

    [Fact]
    public async Task PipeClient_ConnectAsync_WhenServerAbsent_ThrowsTimeoutException()
    {
        var pipeName = $"WinUpkeep-{Guid.NewGuid():N}";
        await using var client = new PipeClient(pipeName);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await client.ConnectAsync(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task PipeClient_StreamConstructor_ForwardsWriteAndRead()
    {
        var pipe = new System.IO.Pipelines.Pipe();
        await using var writerClient = new PipeClient(Stream.Null, pipe.Writer.AsStream(), leaveOpen: false);
        await using var readerClient = new PipeClient(pipe.Reader.AsStream(), Stream.Null, leaveOpen: false);

        await writerClient.ConnectAsync(TimeSpan.FromMilliseconds(50));
        var expected = new LogEventMessage(
            new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc),
            "Git.Git",
            "Forwarded line",
            IsError: true);

        await writerClient.WriteAsync(expected);
        await pipe.Writer.CompleteAsync();

        var actual = Assert.IsType<LogEventMessage>(await readerClient.ReadAsync());
        Assert.Equal(expected, actual);
        Assert.Null(await readerClient.ReadAsync());
    }

    private sealed class BlockingExecutionService(
        TaskCompletionSource started,
        TaskCompletionSource? cancelled = null) : IPackageExecutionService
    {
        public PackageSource Source => PackageSource.WinGet;
        public List<string> StartedIds { get; } = [];

        public async Task<UpgradeResult> UpgradePackageAsync(
            PackageItem package,
            bool interactive = false,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default)
        {
            StartedIds.Add(package.Id);
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new UpgradeResult(PackageStatus.Success, 0);
            }
            catch (OperationCanceledException)
            {
                cancelled?.TrySetResult();
                return new UpgradeResult(PackageStatus.Cancelled, -1, "Operation cancelled by user.");
            }
        }
    }

    private sealed class LogFloodExecutionService(
        int lineCount,
        TaskCompletionSource? floodCompleted = null) : IPackageExecutionService
    {
        public PackageSource Source => PackageSource.WinGet;

        public Task<UpgradeResult> UpgradePackageAsync(
            PackageItem package,
            bool interactive = false,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default)
        {
            for (int i = 0; i < lineCount; i++)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, $"Log flood line {i}"));
            }

            floodCompleted?.TrySetResult();
            return Task.FromResult(new UpgradeResult(PackageStatus.Success, 0));
        }
    }

    private sealed class FloodThenThrowExecutionService(
        int lineCount,
        TaskCompletionSource floodCompleted,
        TaskCompletionSource throwsEntered) : IPackageExecutionService
    {
        public PackageSource Source => PackageSource.WinGet;

        public Task<UpgradeResult> UpgradePackageAsync(
            PackageItem package,
            bool interactive = false,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default)
        {
            if (package.Id == "Flood.Pkg")
            {
                for (int i = 0; i < lineCount; i++)
                {
                    progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, $"Log flood line {i}"));
                }

                floodCompleted.TrySetResult();
                return Task.FromResult(new UpgradeResult(PackageStatus.Success, 0));
            }

            throwsEntered.TrySetResult();
            throw new InvalidOperationException("Simulated package failure");
        }
    }

    [Fact]
    public async Task RunAsync_ReaderLoopNonCancellationException_LogsToFatalLog()
    {
        var fatalLogPath = Path.Combine(Path.GetTempPath(), "WinUpkeep_FatalLog_" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var (server, worker, s2w, w2s) = CreateDuplexRig();
            await using var _ = server;
            await using var __ = worker;

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new ElevatedWorkerHandler(new BlockingStartExecutionService(firstStarted), fatalLogPath);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

            Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
            await server.WriteAsync(new RunBatchMessage([
                new BatchPackageTarget("Pkg.One", "Pkg One", "1.0.0", "2.0.0", "winget")
            ]), cts.Token);

            await firstStarted.Task.WaitAsync(cts.Token);

            // Send invalid JSON without newline? No, write malformed JSON + newline so ReadAsync throws InvalidDataException/JsonException
            await s2w.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes("{invalid-json\n"), cts.Token);
            await s2w.Writer.FlushAsync(cts.Token);

            var messages = await DrainUntilBatchResultAsync(server, cts.Token);
            await s2w.Writer.CompleteAsync();
            await w2s.Writer.CompleteAsync();
            await workerTask;

            Assert.True(File.Exists(fatalLogPath));
            var logText = await File.ReadAllTextAsync(fatalLogPath);
            Assert.Contains("IPC reader loop failed", logText);
        }
        finally
        {
            try { if (File.Exists(fatalLogPath)) File.Delete(fatalLogPath); } catch { }
        }
    }

    private sealed class BlockingStartExecutionService(TaskCompletionSource started) : IPackageExecutionService
    {
        public PackageSource Source => PackageSource.WinGet;

        public async Task<UpgradeResult> UpgradePackageAsync(
            PackageItem package,
            bool interactive = false,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new UpgradeResult(PackageStatus.Success, 0);
        }
    }

    [Fact]
    public async Task RunAsync_PipeBreaksWhileSendingBatchResult_DoesNotWriteFatalLogAndExitsZero()
    {
        var fatalLogPath = Path.Combine(Path.GetTempPath(), "WinUpkeep_BatchResultPipeBreak_" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var serverToWorker = new System.IO.Pipelines.Pipe();
            var workerToServer = new System.IO.Pipelines.Pipe();

            var batchResultWriteEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowBatchResultWriteToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readFaultGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var server = new NdjsonPipeChannel(
                workerToServer.Reader.AsStream(),
                serverToWorker.Writer.AsStream(),
                leaveOpen: false);

            var workerReadStream = new FaultingAfterMessageReadStream(
                serverToWorker.Reader.AsStream(),
                readFaultGate.Task);
            var workerWriteStream = new InterceptingBatchResultWriteStream(
                workerToServer.Writer.AsStream(),
                batchResultWriteEntered,
                allowBatchResultWriteToFinish.Task);

            await using var worker = new NdjsonPipeChannel(workerReadStream, workerWriteStream, leaveOpen: false);

            var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, "OK", ""));
            var handler = new ElevatedWorkerHandler(new WinGetExecutionService(fakeRunner), fatalLogPath);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

            Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
            await server.WriteAsync(new RunBatchMessage([
                new BatchPackageTarget("Git.Git", "Git", "1.0", "2.0", "winget")
            ]), cts.Token);

            await batchResultWriteEntered.Task.WaitAsync(cts.Token);
            readFaultGate.TrySetResult();
            await Task.Delay(50, cts.Token);
            allowBatchResultWriteToFinish.TrySetResult();

            var exitCode = await workerTask.WaitAsync(cts.Token);
            Assert.Equal(0, exitCode);
            Assert.False(File.Exists(fatalLogPath));
        }
        finally
        {
            try { if (File.Exists(fatalLogPath)) File.Delete(fatalLogPath); } catch { }
        }
    }

    private sealed class InterceptingBatchResultWriteStream(
        Stream inner,
        TaskCompletionSource batchResultWriteEntered,
        Task allowFinish) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var text = System.Text.Encoding.UTF8.GetString(buffer.Span);
            if (text.Contains("\"batchResult\"", StringComparison.Ordinal))
            {
                batchResultWriteEntered.TrySetResult();
                await allowFinish.WaitAsync(cancellationToken);
            }

            await inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class FaultingAfterMessageReadStream(Stream inner, Task faultGate) : Stream
    {
        private int _reads;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads == 0)
            {
                _reads++;
                return await inner.ReadAsync(buffer, cancellationToken);
            }

            await faultGate.WaitAsync(cancellationToken);
            throw new IOException("Simulated pipe disconnect after BatchResult");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task ExecuteBatchAsync_ExceptionContainingAuthToken_RedactsTokenInFatalLog()
    {
        var fatalLogPath = Path.Combine(Path.GetTempPath(), "WinUpkeep_ExecBatchRedact_" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var serverToWorker = new System.IO.Pipelines.Pipe();
            var workerToServer = new System.IO.Pipelines.Pipe();

            await using var server = new NdjsonPipeChannel(
                workerToServer.Reader.AsStream(),
                serverToWorker.Writer.AsStream(),
                leaveOpen: false);

            var workerWriteStream = new ThrowOnBatchResultWriteStream(
                workerToServer.Writer.AsStream(),
                $"Write failed for token {TestToken}");

            await using var worker = new NdjsonPipeChannel(
                serverToWorker.Reader.AsStream(),
                workerWriteStream,
                leaveOpen: false);

            var fakeService = new FakePackageExecutionService(PackageSource.WinGet);
            var handler = new ElevatedWorkerHandler(fakeService, fatalLogPath);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

            Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
            await server.WriteAsync(new RunBatchMessage([
                new BatchPackageTarget("Git.Git", "Git", "1.0", "2.0", "winget")
            ]), cts.Token);

            var exitCode = await workerTask.WaitAsync(cts.Token);
            Assert.Equal(1, exitCode);
            Assert.True(File.Exists(fatalLogPath));

            var logText = await File.ReadAllTextAsync(fatalLogPath, cts.Token);
            Assert.Contains("Elevated batch execution aborted", logText, StringComparison.Ordinal);
            Assert.Contains("<REDACTED>", logText, StringComparison.Ordinal);
            Assert.DoesNotContain(TestToken, logText, StringComparison.Ordinal);
        }
        finally
        {
            try { if (File.Exists(fatalLogPath)) File.Delete(fatalLogPath); } catch { }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("invalid token with spaces 0000000000")]
    public async Task RunAsync_InvalidAuthToken_WritesFatalLogAndReturnsOne(string invalidToken)
    {
        var fatalLogPath = Path.Combine(Path.GetTempPath(), "WinUpkeep_InvalidToken_" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var (_, worker, _, _) = CreateDuplexRig();
            await using var _ = worker;

            var fakeService = new FakePackageExecutionService(PackageSource.WinGet);
            var handler = new ElevatedWorkerHandler(fakeService, fatalLogPath);

            var exitCode = await handler.RunAsync(worker, invalidToken);

            Assert.Equal(1, exitCode);
            Assert.Empty(fakeService.Invocations);
            Assert.True(File.Exists(fatalLogPath));
            var logText = await File.ReadAllTextAsync(fatalLogPath);
            Assert.Contains("Invalid IPC authentication token.", logText, StringComparison.Ordinal);
        }
        finally
        {
            try { if (File.Exists(fatalLogPath)) File.Delete(fatalLogPath); } catch { }
        }
    }

    [Fact]
    public async Task RunAsync_UnexpectedNonNullHandshakeMessage_WritesFatalLogAndReturnsOne()
    {
        var fatalLogPath = Path.Combine(Path.GetTempPath(), "WinUpkeep_UnexpectedHandshake_" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var (server, worker, _, _) = CreateDuplexRig();
            await using var _ = server;
            await using var __ = worker;

            var fakeService = new FakePackageExecutionService(PackageSource.WinGet);
            var handler = new ElevatedWorkerHandler(fakeService, fatalLogPath);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

            Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
            await server.WriteAsync(new LogEventMessage(DateTime.UtcNow, "Git.Git", "unexpected"), cts.Token);

            Assert.Equal(1, await workerTask);
            Assert.Empty(fakeService.Invocations);
            Assert.True(File.Exists(fatalLogPath));
            var logText = await File.ReadAllTextAsync(fatalLogPath, cts.Token);
            Assert.Contains("unexpected message type 'LogEventMessage'", logText, StringComparison.Ordinal);
        }
        finally
        {
            try { if (File.Exists(fatalLogPath)) File.Delete(fatalLogPath); } catch { }
        }
    }

    [Fact]
    public async Task RunAsync_MidBatchCancelWithDuplicateRemainingIds_SkipsDuplicateInCancelledSettlement()
    {
        var (server, worker, _, _) = CreateDuplexRig();
        await using var _ = server;
        await using var __ = worker;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingService = new BlockingExecutionService(started);
        var handler = new ElevatedWorkerHandler(blockingService);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workerTask = handler.RunAsync(worker, TestToken, cts.Token);

        Assert.IsType<AuthMessage>(await server.ReadAsync(cts.Token));
        await server.WriteAsync(new RunBatchMessage([
            new BatchPackageTarget("First.Pkg", "First", "1.0", "2.0", "winget"),
            new BatchPackageTarget("Second.Pkg", "Second", "1.0", "2.0", "winget"),
            new BatchPackageTarget("second.pkg", "Second Dup", "1.0", "2.0", "winget")
        ]), cts.Token);

        await started.Task.WaitAsync(cts.Token);
        await server.WriteAsync(new CancelRequestMessage(), cts.Token);

        var messages = await DrainUntilBatchResultAsync(server, cts.Token);
        Assert.Equal(0, await workerTask);

        var secondCancelledStatuses = messages
            .OfType<StatusUpdateMessage>()
            .Where(s => string.Equals(s.PackageId, "Second.Pkg", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var singleSecond = Assert.Single(secondCancelledStatuses);
        Assert.Equal("Second.Pkg", singleSecond.PackageId);
        Assert.Equal(PackageStatus.Cancelled, singleSecond.Status);

        var batchResult = Assert.IsType<BatchResultMessage>(messages.Last());
        Assert.True(batchResult.WasCancelled);
        Assert.Equal(2, batchResult.Results.Count);
    }

    [Theory]
    [InlineData("Missing value for --pipe-name.", "--elevated-worker", "--pipe-name")]
    [InlineData("Missing value for --auth-token.", "--elevated-worker", "--pipe-name", "WinUpkeep-0123456789abcdef0123456789abcdef", "--auth-token")]
    [InlineData("Unrecognized worker argument at index 1.", "--elevated-worker", "--unknown-flag", "value")]
    public async Task RunFromArgsAsync_MissingValueOrUnknownFlag_ReturnsOneAndLogsParseError(string expectedError, params string[] args)
    {
        var fatalLogPath = Path.Combine(Path.GetTempPath(), "WinUpkeep_ArgParse_" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var handler = new ElevatedWorkerHandler(new FakePackageExecutionService(PackageSource.WinGet), fatalLogPath);
            var exitCode = await handler.RunFromArgsAsync(args);

            Assert.Equal(1, exitCode);
            Assert.True(File.Exists(fatalLogPath));
            var logText = await File.ReadAllTextAsync(fatalLogPath);
            Assert.Contains(expectedError, logText, StringComparison.Ordinal);
        }
        finally
        {
            try { if (File.Exists(fatalLogPath)) File.Delete(fatalLogPath); } catch { }
        }
    }

    [Fact]
    public void WriteFatalLog_ConcurrentWrites_PreservesAllEntriesWithoutDropping()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinUpkeep_FatalConcurrent_" + Guid.NewGuid().ToString("N"));
        var fatalLogPath = Path.Combine(tempDir, "worker-fatal.log");

        try
        {
            var handler = new ElevatedWorkerHandler(new FakePackageExecutionService(PackageSource.WinGet), fatalLogPath);
            const int totalEntries = 50;

            Parallel.For(0, totalEntries, i =>
            {
                handler.WriteFatalLog($"ConcurrentFatal-{i:D2} with {TestToken}", TestToken);
            });

            Assert.True(File.Exists(fatalLogPath));
            var content = File.ReadAllText(fatalLogPath);
            Assert.DoesNotContain(TestToken, content, StringComparison.Ordinal);
            for (int i = 0; i < totalEntries; i++)
            {
                Assert.Contains($"ConcurrentFatal-{i:D2}", content, StringComparison.Ordinal);
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class ThrowOnBatchResultWriteStream(Stream inner, string exceptionMessage) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var text = System.Text.Encoding.UTF8.GetString(buffer.Span);
            if (text.Contains("\"batchResult\"", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(exceptionMessage);
            }

            return inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
