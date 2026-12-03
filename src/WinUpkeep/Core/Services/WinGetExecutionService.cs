namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class WinGetExecutionService : IPackageExecutionService
{
    private static readonly Regex PackageIdRegex = new(
        @"^[a-zA-Z0-9][a-zA-Z0-9_\-\.\+]{0,127}\z",
        RegexOptions.Compiled);

    private static readonly Regex SourceNameRegex = new(
        @"^[a-zA-Z0-9][a-zA-Z0-9_\-\.]{0,63}\z",
        RegexOptions.Compiled);

    internal static bool IsValidPackageId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        !id.EndsWith('…') &&
        !id.EndsWith("...") &&
        PackageIdRegex.IsMatch(id);

    internal static bool IsValidSourceName(string? sourceName) =>
        !string.IsNullOrWhiteSpace(sourceName) &&
        SourceNameRegex.IsMatch(sourceName);

    internal static string ResolveWinGetExe()
    {
        string? windowsAppsPath = null;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            windowsAppsPath = Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(windowsAppsPath))
            {
                return windowsAppsPath;
            }
        }

        if (NodeCliResolution.FindExecutableOnPath("winget.exe") is { } pathWinGet)
        {
            return pathWinGet;
        }

        return windowsAppsPath ?? (!string.IsNullOrWhiteSpace(Environment.SystemDirectory)
            ? Path.Combine(Environment.SystemDirectory, "winget.exe")
            : "winget");
    }

    private static readonly TimeSpan DefaultNonInteractiveTimeout = TimeSpan.FromMinutes(10);
    private const int WingetUserScopeRequiredCode = unchecked((int)0x8A15007D); // -1978335107

    private readonly IProcessRunner _processRunner;
    private readonly TimeSpan _nonInteractiveTimeout;

    public PackageSource Source => PackageSource.WinGet;

    public WinGetExecutionService(
        IProcessRunner processRunner,
        TimeSpan? nonInteractiveTimeout = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        if (nonInteractiveTimeout is { } t && t <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(nonInteractiveTimeout), "Timeout must be positive.");
        }

        _nonInteractiveTimeout = nonInteractiveTimeout ?? DefaultNonInteractiveTimeout;
    }

    public async Task<UpgradeResult> UpgradePackageAsync(
        PackageItem package,
        bool interactive = false,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);

        if (string.IsNullOrWhiteSpace(package.Id))
        {
            var msg = "Package ID cannot be empty.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id ?? string.Empty, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }

        if (package.Id.EndsWith('…') || package.Id.EndsWith("..."))
        {
            var msg = $"Package ID '{package.Id}' is truncated with an ellipsis. Manual upgrade required.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.ManualUpgradeRequired, -1, msg);
        }

        if (!IsValidPackageId(package.Id))
        {
            var msg = $"Invalid package identifier '{package.Id}'.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }

        if (!string.IsNullOrWhiteSpace(package.SourceName) && !IsValidSourceName(package.SourceName))
        {
            var msg = $"Invalid source name '{package.SourceName}'.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }

        var arguments = new List<string>
        {
            "upgrade",
            "--id",
            package.Id,
            "--exact"
        };

        if (interactive)
        {
            arguments.Add("--interactive");
        }
        else
        {
            arguments.Add("--silent");
            arguments.Add("--disable-interactivity");
            arguments.Add("--accept-source-agreements");
            arguments.Add("--accept-package-agreements");
        }

        if (!string.IsNullOrWhiteSpace(package.SourceName))
        {
            arguments.Add("--source");
            arguments.Add(package.SourceName);
        }

        var stdoutProgress = progress != null
            ? new ActionProgress<string>(line => progress.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, line)))
            : null;

        var stderrProgress = progress != null
            ? new ActionProgress<string>(line => progress.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, line, IsError: true)))
            : null;

        try
        {
            var result = await _processRunner.RunAsync(
                ResolveWinGetExe(),
                arguments,
                workingDirectory: Environment.SystemDirectory,
                standardOutput: stdoutProgress,
                standardError: stderrProgress,
                timeout: interactive ? null : _nonInteractiveTimeout,
                ct: ct).ConfigureAwait(false);

            if (result.TimedOut)
            {
                var msg = $"Winget upgrade timed out for package '{package.Id}'.";
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
                return new UpgradeResult(PackageStatus.Failed, -1, msg);
            }

            if (result.ExitCode == 0)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, $"Successfully upgraded package '{package.Id}'."));
                return new UpgradeResult(PackageStatus.Success, 0);
            }

            const int WingetInteractiveRequiredCode = unchecked((int)0x8A150114); // -1978334956
            if (result.ExitCode == WingetInteractiveRequiredCode)
            {
                var msg = "Winget requires manual or interactive upgrade (exit code 0x8A150114).";
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
                return new UpgradeResult(PackageStatus.ManualUpgradeRequired, result.ExitCode, msg);
            }

            if (result.ExitCode == WingetUserScopeRequiredCode)
            {
                progress?.Report(new OperationLogEvent(
                    DateTime.UtcNow,
                    package.Id,
                    $"WinGet package {package.Id} requires standard-user execution (0x8A15007D).",
                    IsError: false));
                return new UpgradeResult(PackageStatus.UserScopeRequired, result.ExitCode, "Requires non-admin run (0x8A15007D).");
            }

            var failMsg = $"Winget upgrade failed with exit code {result.ExitCode}.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, failMsg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, result.ExitCode, failMsg);
        }
        catch (OperationCanceledException)
        {
            var msg = "Operation cancelled by user.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Cancelled, -1, msg);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            var msg = "Executable 'winget' not found on system PATH.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            var msg = $"Failed to launch 'winget': {ex.Message}";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }
    }

    private sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
