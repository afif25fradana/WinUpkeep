namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        string? workingDirectory = null,
        IProgress<string>? standardOutput = null,
        IProgress<string>? standardError = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        if (timeout is { } t && t != Timeout.InfiniteTimeSpan && (t <= TimeSpan.Zero || t.TotalMilliseconds > uint.MaxValue - 1))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout must be positive or Timeout.InfiniteTimeSpan.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }
        else if (!string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            startInfo.WorkingDirectory = Environment.SystemDirectory;
        }

        if (environmentVariables != null)
        {
            foreach (var (key, value) in environmentVariables)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = new Process { StartInfo = startInfo };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process: {fileName}");
        }

        var stdoutLock = new object();
        var stderrLock = new object();
        var stdoutSb = new StringBuilder();
        var stderrSb = new StringBuilder();

        static async Task ReadLinesAsync(TextReader reader, StringBuilder sb, object sbLock, IProgress<string>? progress)
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                lock (sbLock)
                {
                    sb.AppendLine(line);
                }
                progress?.Report(line);
            }
        }

        var stdoutTask = ReadLinesAsync(process.StandardOutput, stdoutSb, stdoutLock, standardOutput);
        var stderrTask = ReadLinesAsync(process.StandardError, stderrSb, stderrLock, standardError);

        using var timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : null;
        using var linkedCts = timeoutCts != null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token)
            : null;

        var effectiveToken = linkedCts?.Token ?? ct;
        bool timedOut = false;

        try
        {
            await process.WaitForExitAsync(effectiveToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SafeKillProcessTree(process, stderrSb, stderrLock, standardError);
            ObserveFault(stdoutTask);
            ObserveFault(stderrTask);
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true)
        {
            timedOut = true;
            SafeKillProcessTree(process, stderrSb, stderrLock, standardError);
        }

        // Bounded stream drainage to prevent deadlocks from inherited grandchild pipes
        bool drainTimedOut = false;
        string? drainError = null;
        var drainTask = Task.WhenAll(stdoutTask, stderrTask);
        try
        {
            await drainTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A grandchild still holds the pipe. Keep the pending readers observable so that
            // process.Dispose() does not surface them as unobserved ObjectDisposedException.
            drainTimedOut = true;
            ObserveFault(drainTask);
        }
        catch (Exception ex)
        {
            // Reader faulted; the exception is observed by this await, captured output stands
            drainError = $"Output drain faulted ({ex.GetType().Name}: {ex.Message}).";
        }

        if (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }

        int exitCode = timedOut ? -1 : process.ExitCode;

        string finalStdout;
        lock (stdoutLock)
        {
            finalStdout = stdoutSb.ToString();
        }

        string finalStderr;
        lock (stderrLock)
        {
            finalStderr = stderrSb.ToString();
        }

        if (drainTimedOut)
        {
            const string drainTimeoutDiagnostic = "Output drain timed out after 500ms; remaining stream data was discarded.";
            finalStderr += $"{drainTimeoutDiagnostic}{Environment.NewLine}";
            standardError?.Report(drainTimeoutDiagnostic);
        }

        if (drainError is not null)
        {
            finalStderr += $"{drainError}{Environment.NewLine}";
            standardError?.Report(drainError);
        }

        return new ProcessResult(
            ExitCode: exitCode,
            StandardOutput: finalStdout,
            StandardError: finalStderr,
            TimedOut: timedOut);
    }

    private static void ObserveFault(Task task) =>
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static void SafeKillProcessTree(
        Process process,
        StringBuilder stderrSb,
        object stderrLock,
        IProgress<string>? standardError)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Process exited between the HasExited check and the kill
        }
        catch (Exception ex) when (ex is Win32Exception or AggregateException)
        {
            string diagnostic = $"Failed to terminate process tree ({ex.GetType().Name}: {ex.Message}); child processes may still be running.";
            lock (stderrLock)
            {
                stderrSb.AppendLine(diagnostic);
            }

            standardError?.Report(diagnostic);
        }
    }
}
