namespace WinUpkeep.Tests.Services;

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Tests.Fakes;

public sealed class NpmDiscoveryServiceTests
{
    private const string SampleOutdatedJson = """
        {
          "npm": {
            "current": "10.8.0",
            "wanted": "10.8.2",
            "latest": "10.8.2"
          }
        }
        """;

    [Fact]
    public async Task DiscoverUpdatesAsync_DirectNodeResolved_InvokesNodeExeWithNpmCliJs()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(1, SampleOutdatedJson, string.Empty));

        var service = new NpmDiscoveryService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));
        var result = await service.DiscoverUpdatesAsync();

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal("C:\\nodejs\\node.exe", invocation.FileName);
        Assert.Equal(
            new[] { "C:\\nodejs\\npm-cli.js", "outdated", "-g", "--depth=0", "--json", "--loglevel=error" },
            invocation.Arguments);
        Assert.NotNull(invocation.EnvironmentVariables);
        Assert.Equal("false", invocation.EnvironmentVariables["NPM_CONFIG_UPDATE_NOTIFIER"]);
        Assert.Equal(TimeSpan.FromSeconds(45), invocation.Timeout);

        var pkg = Assert.Single(result);
        Assert.Equal("npm", pkg.Id);
        Assert.Equal(PackageSource.NpmGlobal, pkg.Source);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenBinaryNotFound_ReturnsEmptyListWithoutCrashing()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new Win32Exception(2, "The system cannot find the file specified."));

        var service = new NpmDiscoveryService(fakeRunner, nodeResolver: () => (null, null));
        var result = await service.DiscoverUpdatesAsync();

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenNodeResolverReturnsNull_FallsBackToCmdExeOnWindows()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(1, SampleOutdatedJson, string.Empty));

        var service = new NpmDiscoveryService(fakeRunner, nodeResolver: () => (null, null));
        var result = await service.DiscoverUpdatesAsync();

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(NodeCliResolution.ResolveCmdExe(), invocation.FileName);
        Assert.Equal(
            new[] { "/d", "/s", "/c", "npm outdated -g --depth=0 --json --loglevel=error" },
            invocation.Arguments);
        Assert.NotNull(invocation.EnvironmentVariables);
        Assert.Equal("false", invocation.EnvironmentVariables["NPM_CONFIG_UPDATE_NOTIFIER"]);
        Assert.Equal(TimeSpan.FromSeconds(45), invocation.Timeout);

        var pkg = Assert.Single(result);
        Assert.Equal("npm", pkg.Id);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenNodeExeThrowsWin32Exception_FallsBackToCmdExeOnWindows()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (file.Equals("C:\\missing\\node.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new Win32Exception(2, "The system cannot find the file specified.");
            }

            return new ProcessResult(1, SampleOutdatedJson, string.Empty);
        });

        var service = new NpmDiscoveryService(
            fakeRunner,
            nodeResolver: () => ("C:\\missing\\node.exe", "C:\\missing\\npm-cli.js"));
        var result = await service.DiscoverUpdatesAsync();

        Assert.Equal(2, fakeRunner.Invocations.Count);
        Assert.Equal("C:\\missing\\node.exe", fakeRunner.Invocations[0].FileName);
        Assert.Equal(NodeCliResolution.ResolveCmdExe(), fakeRunner.Invocations[1].FileName);
        Assert.Equal(
            new[] { "/d", "/s", "/c", "npm outdated -g --depth=0 --json --loglevel=error" },
            fakeRunner.Invocations[1].Arguments);
        Assert.Single(result);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_RespectsCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "{}", string.Empty));

        var service = new NpmDiscoveryService(fakeRunner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DiscoverUpdatesAsync(ct: cts.Token));
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenTimedOut_ThrowsTimeoutException()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(-1, string.Empty, "Timed out", TimedOut: true));

        var service = new NpmDiscoveryService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        await Assert.ThrowsAsync<TimeoutException>(() => service.DiscoverUpdatesAsync());
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenUnexpectedExitCode_ThrowsInvalidOperationException()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(127, string.Empty, "Unexpected failure"));

        var service = new NpmDiscoveryService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DiscoverUpdatesAsync());
        Assert.Contains("Unexpected failure", ex.Message);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_PassesSystemDirectoryAsWorkingDirectory()
    {
        if (string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            return;
        }

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "{}", string.Empty));

        var service = new NpmDiscoveryService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));
        await service.DiscoverUpdatesAsync();

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(Environment.SystemDirectory, invocation.WorkingDirectory);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenInvalidJson_ThrowsJsonException()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(1, "npm ERR! not json", string.Empty));

        var service = new NpmDiscoveryService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        await Assert.ThrowsAnyAsync<JsonException>(() => service.DiscoverUpdatesAsync());
    }
}
