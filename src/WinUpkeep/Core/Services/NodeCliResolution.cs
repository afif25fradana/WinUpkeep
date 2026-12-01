namespace WinUpkeep.Core.Services;

using System.IO;
using System.Runtime.InteropServices;

public delegate (string? NodePath, string? NpmCliPath) NodeCliResolver();

internal static class NodeCliResolution
{
    internal static IReadOnlyDictionary<string, string> CreateNpmEnvironment() =>
        new Dictionary<string, string>
        {
            ["NPM_CONFIG_UPDATE_NOTIFIER"] = "false"
        };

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
            var rooted = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            if (File.Exists(rooted))
            {
                return rooted;
            }
        }

        return "cmd.exe";
    }

    internal static (string? NodePath, string? NpmCliPath) DefaultResolve()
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

    internal static string? FindExecutableOnPath(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
        {
            return null;
        }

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
}
