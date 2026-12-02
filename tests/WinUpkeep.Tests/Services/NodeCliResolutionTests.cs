namespace WinUpkeep.Tests.Services;

using System.IO;
using System.Runtime.InteropServices;
using WinUpkeep.Core.Services;
using Xunit;

public sealed class NodeCliResolutionTests : IDisposable
{
    private readonly string _tempRoot;

    public NodeCliResolutionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "WinUpkeep_NodeCli_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void ResolveCmdExe_WhenSystemDirectoryIsSet_ReturnsRootedSystemCmdExe()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            return;
        }

        string expected = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.Equal(expected, NodeCliResolution.ResolveCmdExe());
    }

    [Fact]
    public void BuildSafePath_WhenNull_ReturnsNull()
    {
        Assert.Null(NodeCliResolution.BuildSafePath(null));
    }

    [Fact]
    public void CreateNpmEnvironment_WhenPathUnset_DoesNotClobberWithEmptyPath()
    {
        var env = NodeCliResolution.CreateNpmEnvironment(pathEnv: null);

        Assert.Equal("false", env["NPM_CONFIG_UPDATE_NOTIFIER"]);
        Assert.False(env.ContainsKey("PATH"));
    }

    [Fact]
    public void CreateNpmEnvironment_SetsUpdateNotifierFalseAndSanitizesPathWhenPresent()
    {
        var env = NodeCliResolution.CreateNpmEnvironment();

        Assert.Equal("false", env["NPM_CONFIG_UPDATE_NOTIFIER"]);
        if (Environment.GetEnvironmentVariable("PATH") is not null)
        {
            Assert.True(env.ContainsKey("PATH"));
        }
    }

    [Fact]
    public void EnumerateSafePathDirectories_ExcludesBaseCurrentRelativeEmptyAndMalformedEntries()
    {
        var validDir = Path.Combine(_tempRoot, "valid dir");
        Directory.CreateDirectory(validDir);

        var baseWithSlash = AppContext.BaseDirectory;
        var baseNoSlash = Path.TrimEndingDirectorySeparator(baseWithSlash);
        var currentNoSlash = Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory);
        var currentWithSlash = currentNoSlash + Path.DirectorySeparatorChar;

        var rawPath = string.Join(
            Path.PathSeparator,
            "",
            "   ",
            ".",
            @"..\relative",
            @"\drive-relative",
            "C:\\illegal\0path",
            baseWithSlash,
            baseNoSlash,
            currentNoSlash,
            currentWithSlash,
            $" \"{validDir}{Path.DirectorySeparatorChar}\" ");

        var result = NodeCliResolution.EnumerateSafePathDirectories(rawPath).ToList();

        var only = Assert.Single(result);
        Assert.Equal(validDir, only);
    }

    [Fact]
    public void FindExecutableOnPath_HandlesQuotedAndSkipsRelativeIllegalAndExcludedDirectories()
    {
        var validDir = Path.Combine(_tempRoot, "bin dir");
        Directory.CreateDirectory(validDir);
        var toolPath = Path.Combine(validDir, "tool.exe");
        File.WriteAllText(toolPath, string.Empty);

        var rawPath = string.Join(
            Path.PathSeparator,
            "",
            ".",
            @"..\rel",
            @"\foo",
            "C:\\bad\0dir",
            "C:\\bad|dir",
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
            $"\"{validDir}\"");

        var found = NodeCliResolution.FindExecutableOnPath("tool.exe", rawPath);

        Assert.Equal(toolPath, found);
    }

    [Fact]
    public void DefaultResolve_WithValidNodeAndNpmCli_ReturnsBothPaths()
    {
        var nodeDir = Path.Combine(_tempRoot, "node-valid");
        var npmBinDir = Path.Combine(nodeDir, "node_modules", "npm", "bin");
        Directory.CreateDirectory(npmBinDir);

        var nodeExe = Path.Combine(nodeDir, "node.exe");
        var npmCli = Path.Combine(npmBinDir, "npm-cli.js");
        File.WriteAllText(nodeExe, string.Empty);
        File.WriteAllText(npmCli, string.Empty);

        var (resolvedNode, resolvedNpmCli) = NodeCliResolution.DefaultResolve($"\"{nodeDir}\"");

        Assert.Equal(nodeExe, resolvedNode);
        Assert.Equal(npmCli, resolvedNpmCli);
    }

    [Fact]
    public void DefaultResolve_WhenNpmCliMissing_ReturnsNullTuple()
    {
        var nodeDir = Path.Combine(_tempRoot, "node-only");
        Directory.CreateDirectory(nodeDir);
        File.WriteAllText(Path.Combine(nodeDir, "node.exe"), string.Empty);

        var (resolvedNode, resolvedNpmCli) = NodeCliResolution.DefaultResolve(nodeDir);

        Assert.Null(resolvedNode);
        Assert.Null(resolvedNpmCli);
    }

    [Fact]
    public async Task ProcessRunner_PathEnvironmentVariableOverride_ReplacesWindowsPathInChildProcess()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var customDir = Path.Combine(_tempRoot, "override");
        Directory.CreateDirectory(customDir);

        var runner = new ProcessRunner();
        var env = new Dictionary<string, string>
        {
            ["PATH"] = customDir
        };

        var result = await runner.RunAsync(
            NodeCliResolution.ResolveCmdExe(),
            new[] { "/d", "/c", "echo %PATH%" },
            environmentVariables: env,
            workingDirectory: Environment.SystemDirectory);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(customDir, result.StandardOutput.Trim(), StringComparer.OrdinalIgnoreCase);
    }
}
