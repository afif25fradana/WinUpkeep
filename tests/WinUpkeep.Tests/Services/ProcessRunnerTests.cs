namespace WinUpkeep.Tests.Services;

using System.Collections.Concurrent;
using System.Diagnostics;
using WinUpkeep.Core.Services;
using Xunit;

public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_StandardCommand_ReturnsExpectedOutputAndExitCode0()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync("cmd.exe", new[] { "/c", "echo WinUpkeep" });

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.Contains("WinUpkeep", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_StreamingProgress_InvokesCallbacksLineByLine()
    {
        var runner = new ProcessRunner();
        var stdoutLines = new ConcurrentQueue<string>();
        var progress = new SyncProgress<string>(line => stdoutLines.Enqueue(line));

        var result = await runner.RunAsync(
            "cmd.exe",
            new[] { "/c", "echo line1&&echo line2" },
            standardOutput: progress);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("line1", stdoutLines);
        Assert.Contains("line2", stdoutLines);
    }

    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }

    [Fact]
    public async Task RunAsync_TimeoutElapsed_KillsProcessTreeAndReturnsTimedOutTrue()
    {
        var runner = new ProcessRunner();
        var sw = Stopwatch.StartNew();

        var result = await runner.RunAsync(
            "cmd.exe",
            new[] { "/c", "ping -n 10 127.0.0.1 >nul" },
            timeout: TimeSpan.FromMilliseconds(250));

        sw.Stop();

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"Elapsed was {sw.ElapsedMilliseconds}ms, expected under 1500ms");
    }

    [Fact]
    public async Task RunAsync_CallerCanceled_ThrowsOperationCanceledException()
    {
        var runner = new ProcessRunner();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await runner.RunAsync(
                "cmd.exe",
                new[] { "/c", "ping -n 10 127.0.0.1 >nul" },
                ct: cts.Token);
        });
    }

    [Fact]
    public async Task RunAsync_GrandchildProcessPipeInheritance_BoundedDrainCompletesUnderSla()
    {
        var runner = new ProcessRunner();
        var sw = Stopwatch.StartNew();

        var result = await runner.RunAsync(
            "cmd.exe",
            new[] { "/c", "start /b cmd /c ping -n 5 127.0.0.1 >nul" });

        sw.Stop();

        Assert.Equal(0, result.ExitCode);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"Bounded drain took {sw.ElapsedMilliseconds}ms, expected under 1500ms");
    }

    [Fact]
    public async Task RunAsync_ProcessExitRace_CompletesCleanlyOnInstantExit()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync("cmd.exe", new[] { "/c", "exit 0" });

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
    }
}
