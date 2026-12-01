namespace WinUpkeep.Tests.ViewModels;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class MainWindowViewModelTests
{
    private static (UpdatesTabViewModel Updates, NpxCacheTabViewModel NpxCache, LogDrawerViewModel LogDrawer) CreateChildViewModels()
    {
        var log = new CollectingProgress<OperationLogEvent>();
        var settings = new InMemorySettingsRepository();
        var updates = new UpdatesTabViewModel(
            Array.Empty<IUpdateDiscoveryService>(),
            Array.Empty<IPackageExecutionService>(),
            new FakeElevatedExecutionService(),
            settings,
            log);
        var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), settings, log);
        var logDrawer = new LogDrawerViewModel();
        return (updates, npxCache, logDrawer);
    }

    [Fact]
    public void Constructor_ExposesChildViewModels()
    {
        var (updates, npxCache, logDrawer) = CreateChildViewModels();

        var vm = new MainWindowViewModel(updates, npxCache, logDrawer);

        Assert.Same(updates, vm.Updates);
        Assert.Same(npxCache, vm.NpxCache);
        Assert.Same(logDrawer, vm.LogDrawer);
    }

    [Fact]
    public void Constructor_NullArguments_ThrowsArgumentNullException()
    {
        var (updates, npxCache, logDrawer) = CreateChildViewModels();

        Assert.Throws<ArgumentNullException>(() => new MainWindowViewModel(null!, npxCache, logDrawer));
        Assert.Throws<ArgumentNullException>(() => new MainWindowViewModel(updates, null!, logDrawer));
        Assert.Throws<ArgumentNullException>(() => new MainWindowViewModel(updates, npxCache, null!));
    }
}
