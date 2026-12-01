namespace WinUpkeep.Tests;

using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class AppStartupTests
{
    private sealed class ThrowingLoadSettingsRepository(int failOnCallNumber) : ISettingsRepository
    {
        private int _loadCalls;

        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default)
        {
            _loadCalls++;
            if (_loadCalls == failOnCallNumber)
            {
                throw new IOException($"Simulated load failure on call {_loadCalls}");
            }

            return Task.FromResult(new AppSettings(autoCheckOnLaunch: false));
        }

        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;

        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> mutator, CancellationToken ct = default) =>
            Task.FromResult(mutator(new AppSettings()));
    }

    [Fact]
    public async Task InitializeTabsAsync_WhenNpxCacheThrows_LogsErrorAndStillInitializesUpdates()
    {
        var log = new CollectingProgress<OperationLogEvent>();
        var repo = new ThrowingLoadSettingsRepository(failOnCallNumber: 1);
        var discovery = new FakeUpdateDiscoveryService(PackageSource.WinGet);

        var updates = new UpdatesTabViewModel(
            new IUpdateDiscoveryService[] { discovery },
            Array.Empty<IPackageExecutionService>(),
            new FakeElevatedExecutionService(),
            new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true)),
            log);

        var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), repo, log);

        await App.InitializeTabsAsync(updates, npxCache, log, CancellationToken.None);

        Assert.Equal(1, discovery.CallCount);
        Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("Simulated load failure on call 1"));
    }

    [Fact]
    public async Task InitializeTabsAsync_WhenUpdatesThrows_LogsErrorWithoutThrowing()
    {
        var log = new CollectingProgress<OperationLogEvent>();
        var failingUpdatesRepo = new ThrowingLoadSettingsRepository(failOnCallNumber: 1);
        var healthyNpxRepo = new InMemorySettingsRepository(new AppSettings(protectedNpxHashes: ["abc123"]));

        var updates = new UpdatesTabViewModel(
            Array.Empty<IUpdateDiscoveryService>(),
            Array.Empty<IPackageExecutionService>(),
            new FakeElevatedExecutionService(),
            failingUpdatesRepo,
            log);

        var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), healthyNpxRepo, log);
        npxCache.Items.Add(new NpxCacheItemViewModel(TestData.Npx("abc123")));

        await App.InitializeTabsAsync(updates, npxCache, log, CancellationToken.None);

        Assert.True(npxCache.Items[0].IsProtected);
        Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("Simulated load failure on call 1"));
    }

    [Fact]
    public async Task InitializeTabsAsync_WhenCancelled_StopsBeforeSecondTabAndDoesNotLogError()
    {
        var log = new CollectingProgress<OperationLogEvent>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var discovery = new FakeUpdateDiscoveryService(PackageSource.WinGet);
        var repo = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true));

        var updates = new UpdatesTabViewModel(
            new IUpdateDiscoveryService[] { discovery },
            Array.Empty<IPackageExecutionService>(),
            new FakeElevatedExecutionService(),
            repo,
            log);

        var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), repo, log);

        await App.InitializeTabsAsync(updates, npxCache, log, cts.Token);

        Assert.Equal(0, discovery.CallCount);
        Assert.Empty(log.Items);
    }

    [Fact]
    public void WriteCrashLog_WritesDiagnosticEntryToLogFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winupkeep-crash-test-{Guid.NewGuid():N}");
        var crashLogPath = Path.Combine(tempDir, "crash.log");

        try
        {
            App.WriteCrashLog("DispatcherUnhandledException", new InvalidOperationException("Boom"), crashLogPath);

            Assert.True(File.Exists(crashLogPath));
            var content = File.ReadAllText(crashLogPath);
            Assert.Contains("DispatcherUnhandledException", content);
            Assert.Contains("InvalidOperationException", content);
            Assert.Contains("Boom", content);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
