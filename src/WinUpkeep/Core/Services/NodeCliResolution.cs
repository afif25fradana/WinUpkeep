namespace WinUpkeep.Core.Services;

using System.IO;
using System.Runtime.InteropServices;

public delegate (string? NodePath, string? NpmCliPath) NodeCliResolver();

internal static class NodeCliResolution
{
    internal static IReadOnlyDictionary<string, string> CreateNpmEnvironment() =>
        CreateNpmEnvironment(Environment.GetEnvironmentVariable("PATH"));

    internal static IReadOnlyDictionary<string, string> CreateNpmEnvironment(string? pathEnv)
    {
        var env = new Dictionary<string, string>
        {
            ["NPM_CONFIG_UPDATE_NOTIFIER"] = "false"
        };

        if (BuildSafePath(pathEnv) is { } safePath)
        {
            env["PATH"] = safePath;
        }

        return env;
    }

    internal static IEnumerable<(string FileName, IReadOnlyList<string> Arguments)> GetInvocations(
        NodeCliResolver? resolver,
        IReadOnlyList<string> npmArgs)
    {
        (string? nodePath, string? npmCliPath) = resolver is not null
            ? resolver()
            : DefaultResolve();

        if (!string.IsNullOrEmpty(nodePath) && !string.IsNullOrEmpty(npmCliPath))
        {
            var directArgs = new List<string>(npmArgs.Count + 1) { npmCliPath };
            directArgs.AddRange(npmArgs);
            yield return (nodePath, directArgs);
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            yield return (ResolveCmdExe(), new[] { "/d", "/s", "/c", $"npm {string.Join(' ', npmArgs)}" });
        }
        else
        {
            yield return ("npm", npmArgs);
        }
    }

    internal static string ResolveCmdExe()
    {
        if (!string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            return Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }

        return "cmd.exe";
    }

    internal static (string? NodePath, string? NpmCliPath) DefaultResolve(string? pathEnv = null)
    {
        string? nodeExe = FindExecutableOnPath("node.exe", pathEnv);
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

    internal static string? BuildSafePath(string? pathEnv) =>
        pathEnv is null
            ? null
            : string.Join(Path.PathSeparator, EnumerateSafePathDirectories(pathEnv));

    internal static IEnumerable<string> EnumerateSafePathDirectories(string? pathEnv = null)
    {
        var rawPath = pathEnv ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            yield break;
        }

        string? normalizedBaseDir = NormalizeDirectory(AppContext.BaseDirectory);
        string? normalizedCurrentDir = NormalizeDirectory(Environment.CurrentDirectory);

        foreach (var rawEntry in rawPath.Split(Path.PathSeparator))
        {
            var trimmed = rawEntry.Trim().Trim('"').Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || !Path.IsPathFullyQualified(trimmed))
            {
                continue;
            }

            string? normalized = NormalizeDirectory(trimmed);
            if (normalized is null)
            {
                continue;
            }

            if (normalizedBaseDir is not null &&
                string.Equals(normalized, normalizedBaseDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (normalizedCurrentDir is not null &&
                string.Equals(normalized, normalizedCurrentDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return normalized;
        }
    }

    internal static string? FindExecutableOnPath(string fileName, string? pathEnv = null)
    {
        foreach (var dir in EnumerateSafePathDirectories(pathEnv))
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

    private static string? NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
