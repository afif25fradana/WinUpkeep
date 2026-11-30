namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public delegate (string? NodePath, string? NpmCliPath) NodeCliResolver();

public sealed class NpmExecutionService : IPackageExecutionService
{
    private readonly IProcessRunner _processRunner;
    private readonly NodeCliResolver? _nodeResolver;

    public PackageSource Source => PackageSource.NpmGlobal;

    public NpmExecutionService(
        IProcessRunner processRunner,
        NodeCliResolver? nodeResolver = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _nodeResolver = nodeResolver;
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

        var env = new Dictionary<string, string>
        {
            ["NPM_CONFIG_UPDATE_NOTIFIER"] = "false"
        };

        (string? nodePath, string? npmCliPath) = _nodeResolver != null
            ? _nodeResolver()
            : DefaultNodeCliResolver();

        string fileName;
        List<string> arguments;

        if (!string.IsNullOrEmpty(nodePath) && !string.IsNullOrEmpty(npmCliPath))
        {
            fileName = nodePath;
            arguments = new List<string> { npmCliPath, "install", "-g", targetSpec };
        }
        else
        {
            // Security barrier: the package-name and version regexes above admit no cmd.exe
            // metacharacter, which is what keeps this single argv element safe (CVE-2024-24576).
            fileName = "cmd.exe";
            arguments = new List<string> { "/d", "/s", "/c", $"npm install -g {targetSpec}" };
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
                fileName,
                arguments,
                environmentVariables: env,
                standardOutput: stdoutProgress,
                standardError: stderrProgress,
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
            var msg = $"Executable '{fileName}' not found on system PATH.";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            var msg = $"Failed to launch '{fileName}': {ex.Message}";
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, package.Id, msg, IsError: true));
            return new UpgradeResult(PackageStatus.Failed, -1, msg);
        }
    }

    private static (string? NodePath, string? NpmCliPath) DefaultNodeCliResolver()
    {
        string? nodeExe = FindExecutableOnPath("node.exe");
        if (!string.IsNullOrEmpty(nodeExe))
        {
            string? nodeDir = Path.GetDirectoryName(nodeExe);
            if (!string.IsNullOrEmpty(nodeDir))
            {
                string npmCli = Path.Combine(nodeDir, "node_modules", "npm", "bin", "npm-cli.js");
                if (File.Exists(npmCli))
                {
                    return (nodeExe, npmCli);
                }
            }
        }

        return (null, null);
    }

    private static string? FindExecutableOnPath(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return null;

        var entries = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var dir in entries)
        {
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
