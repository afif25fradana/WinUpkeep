namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class NpmExecutionService : IPackageExecutionService
{
    private static readonly TimeSpan DefaultExecutionTimeout = TimeSpan.FromMinutes(10);

    private readonly IProcessRunner _processRunner;
    private readonly NodeCliResolver? _nodeResolver;
    private readonly TimeSpan _executionTimeout;

    public PackageSource Source => PackageSource.NpmGlobal;

    public NpmExecutionService(
        IProcessRunner processRunner,
        NodeCliResolver? nodeResolver = null,
        TimeSpan? executionTimeout = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _nodeResolver = nodeResolver;
        if (executionTimeout is { } t && t <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(executionTimeout), "Timeout must be positive.");
        }

        _executionTimeout = executionTimeout ?? DefaultExecutionTimeout;
    }

    public static IReadOnlyList<PackageItem> OrderBatchWithSelfUpdateLast(IEnumerable<PackageItem> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var list = packages.ToList();
        var nonNpm = list.Where(p => !string.Equals(p.Id, "npm", StringComparison.OrdinalIgnoreCase)).ToList();
        var npmList = list.Where(p => string.Equals(p.Id, "npm", StringComparison.OrdinalIgnoreCase)).ToList();
        nonNpm.AddRange(npmList);
        return nonNpm;
    }

    public async Task<UpgradeResult> UpgradePackageAsync(
        PackageItem package,
        bool interactive = false,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);

        if (!NpmOutdatedParser.IsValidPackageName(package.Id))
        {
            var msg = $"Invalid npm package name '{package.Id}'.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }

        string targetVersion;
        if (!string.IsNullOrWhiteSpace(package.AvailableVersion))
        {
            if (!NpmOutdatedParser.IsValidVersion(package.AvailableVersion))
            {
                var msg = $"Invalid available version '{package.AvailableVersion}' for package '{package.Id}'.";
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
                return new UpgradeResult(PackageStatus.Failed, -1, msg);
            }
            targetVersion = package.AvailableVersion;
        }
        else
        {
            targetVersion = "latest";
        }

        string targetSpec = $"{package.Id}@{targetVersion}";
        var env = NodeCliResolution.CreateNpmEnvironment();

        // Package-name and version regexes above admit no cmd.exe metacharacter,
        // keeping the cmd.exe /d /s /c fallback argument safe (CVE-2024-24576).
        var invocations = NodeCliResolution.GetInvocations(_nodeResolver, new[] { "install", "-g", targetSpec });

        var stdoutProgress = progress != null
            ? new ActionProgress<string>(line => progress.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, line)))
            : null;

        var stderrProgress = progress != null
            ? new ActionProgress<string>(line => progress.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, line, IsError: true)))
            : null;

        string lastFileName = "cmd.exe";

        foreach (var (fileName, arguments) in invocations)
        {
            lastFileName = fileName;

            try
            {
                var result = await _processRunner.RunAsync(
                    fileName,
                    arguments,
                    environmentVariables: env,
                    workingDirectory: Environment.SystemDirectory,
                    standardOutput: stdoutProgress,
                    standardError: stderrProgress,
                    timeout: _executionTimeout,
                    ct: ct).ConfigureAwait(false);

                if (result.TimedOut)
                {
                    var msg = $"npm upgrade timed out for package '{package.Id}'.";
                    progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
                    return new UpgradeResult(PackageStatus.Failed, -1, msg);
                }

                if (result.ExitCode == 0)
                {
                    progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, $"Successfully upgraded package '{package.Id}'."));
                    return new UpgradeResult(PackageStatus.Success, 0);
                }

                var failMsg = $"npm install failed with exit code {result.ExitCode}.";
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
                // Try the next invocation candidate (e.g., cmd.exe shim fallback)
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                var msg = $"Failed to launch '{fileName}': {ex.Message}";
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
                return new UpgradeResult(PackageStatus.Failed, -1, msg);
            }
        }

        var notFoundMsg = $"Executable '{lastFileName}' not found on system PATH.";
        progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, notFoundMsg, IsError: true));
        return new UpgradeResult(PackageStatus.Failed, -1, notFoundMsg);
    }

    private sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
