namespace WinUpkeep.Tests.Services;

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Elapsed was {sw.ElapsedMilliseconds}ms, expected under 5000ms");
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
        var stderrLines = new ConcurrentQueue<string>();
        var stderrProgress = new SyncProgress<string>(line => stderrLines.Enqueue(line));
        var sw = Stopwatch.StartNew();

        var result = await runner.RunAsync(
            "cmd.exe",
            new[] { "/c", "start /b cmd /c ping -n 10 127.0.0.1 >nul" },
            standardError: stderrProgress);

        sw.Stop();

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Output drain timed out after 500ms", result.StandardError);
        Assert.Contains(stderrLines, line => line.Contains("Output drain timed out after 500ms", StringComparison.Ordinal));
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Bounded drain took {sw.ElapsedMilliseconds}ms, expected under 5000ms");
    }

    [Fact]
    public async Task RunAsync_WhenWorkingDirectoryOmitted_DefaultsToSystemDirectory()
    {
        if (string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            return;
        }

        var runner = new ProcessRunner();
        var result = await runner.RunAsync("cmd.exe", new[] { "/c", "cd" });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Environment.SystemDirectory, result.StandardOutput.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_ProcessExitRace_CompletesCleanlyOnInstantExit()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync("cmd.exe", new[] { "/c", "exit 0" });

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(4294967295)]
    public async Task RunAsync_InvalidTimeout_ThrowsArgumentOutOfRangeBeforeStartingProcess(double timeoutMs)
    {
        var runner = new ProcessRunner();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            runner.RunAsync(
                "nonexistent-binary-must-not-start.exe",
                Array.Empty<string>(),
                timeout: TimeSpan.FromMilliseconds(timeoutMs)));
    }

    [Fact]
    public async Task RunAsync_InfiniteTimeout_Succeeds()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync(
            "cmd.exe",
            new[] { "/c", "exit 0" },
            timeout: Timeout.InfiniteTimeSpan);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task RunAsync_EnvironmentVariablesAndWorkingDirectory_ForwardsToChildProcess()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinUpkeep_ProcDir_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var runner = new ProcessRunner();
            var env = new Dictionary<string, string>
            {
                ["WINUPKEEP_TEST_ENV"] = "forwarded_value_99"
            };

            var result = await runner.RunAsync(
                "cmd.exe",
                new[] { "/c", "echo %WINUPKEEP_TEST_ENV%&&cd" },
                environmentVariables: env,
                workingDirectory: tempDir);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("forwarded_value_99", result.StandardOutput);
            Assert.Contains(tempDir, result.StandardOutput, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RunAsync_StandardErrorStreamingAndCapture_CapturesAndReportsLines()
    {
        var runner = new ProcessRunner();
        var stderrLines = new ConcurrentQueue<string>();
        var stderrProgress = new SyncProgress<string>(line => stderrLines.Enqueue(line));

        var result = await runner.RunAsync(
            "cmd.exe",
            new[] { "/c", "echo err1>&2&echo err2>&2" },
            standardError: stderrProgress);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("err1", result.StandardError);
        Assert.Contains("err2", result.StandardError);
        Assert.Contains("err1", stderrLines);
        Assert.Contains("err2", stderrLines);
    }

    [Fact]
    public async Task RunAsync_NonZeroExitCode_ReturnsActualExitCode()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync("cmd.exe", new[] { "/c", "exit 42" });

        Assert.Equal(42, result.ExitCode);
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task RunAsync_MissingBinary_ThrowsWin32Exception()
    {
        var runner = new ProcessRunner();

        await Assert.ThrowsAsync<Win32Exception>(() =>
            runner.RunAsync("winupkeep-missing-binary-does-not-exist.exe", Array.Empty<string>()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RunAsync_NullOrWhitespaceFileName_ThrowsArgumentException(string? fileName)
    {
        var runner = new ProcessRunner();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            runner.RunAsync(fileName!, Array.Empty<string>()));
    }

    [Fact]
    public async Task RunAsync_NullArguments_ThrowsArgumentNullException()
    {
        var runner = new ProcessRunner();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.RunAsync("cmd.exe", null!));
    }
}
