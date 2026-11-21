namespace WinUpkeep.Tests.Services;

using System.ComponentModel;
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
    public async Task DiscoverUpdatesAsync_ExecutesNpmOutdatedWithGlobalAndJsonFlags()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(1, SampleOutdatedJson, string.Empty));

        var service = new NpmDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(fakeRunner.Invocations);
        var invocation = fakeRunner.Invocations[0];
        Assert.True(invocation.FileName.Contains("npm", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("outdated", invocation.Arguments);
        Assert.Contains("-g", invocation.Arguments);
        Assert.Contains("--depth=0", invocation.Arguments);
        Assert.Contains("--json", invocation.Arguments);
        Assert.Contains("--loglevel=error", invocation.Arguments);
        Assert.NotNull(invocation.EnvironmentVariables);
        Assert.Equal("false", invocation.EnvironmentVariables["NPM_CONFIG_UPDATE_NOTIFIER"]);
        Assert.Equal(TimeSpan.FromSeconds(45), invocation.Timeout);

        Assert.Single(result);
        Assert.Equal("npm", result[0].Id);
        Assert.Equal(PackageSource.NpmGlobal, result[0].Source);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenBinaryNotFound_ReturnsEmptyListWithoutCrashing()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new Win32Exception(2, "The system cannot find the file specified."));

        var service = new NpmDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WindowsShimResolution_TriesAlternativeBinaryWhenFirstFails()
    {
        var attemptedFiles = new List<string>();

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            attemptedFiles.Add(file);
            if (file.Equals("npm", StringComparison.OrdinalIgnoreCase))
            {
                throw new Win32Exception(2, "The system cannot find the file specified.");
            }

            if (file.Equals("npm.cmd", StringComparison.OrdinalIgnoreCase))
            {
                return new ProcessResult(1, SampleOutdatedJson, string.Empty);
            }

            throw new Win32Exception(2, "Not found");
        });

        var service = new NpmDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.NotEmpty(attemptedFiles);
        Assert.Single(result);
        Assert.Equal("npm", result[0].Id);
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
}
