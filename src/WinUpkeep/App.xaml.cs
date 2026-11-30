using System.Windows;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Presentation.Services;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Presentation.Views;

namespace WinUpkeep;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settingsRepository = new JsonSettingsRepository();
        var processRunner = new ProcessRunner();

        var logDrawer = new LogDrawerViewModel();

        // Created here, on the UI thread, so every report is marshalled by Progress<T>
        IProgress<OperationLogEvent> log = new Progress<OperationLogEvent>(logDrawer.Append);

        var updates = new UpdatesTabViewModel(
            new IUpdateDiscoveryService[]
            {
                new WinGetDiscoveryService(processRunner),
                new NpmDiscoveryService(processRunner)
            },
            new IPackageExecutionService[]
            {
                new WinGetExecutionService(processRunner),
                new NpmExecutionService(processRunner)
            },
            new UnavailableElevatedExecutionService(),
            settingsRepository,
            log);

        var npxCache = new NpxCacheTabViewModel(new NpxCacheService(processRunner), settingsRepository, log);

        var mainWindow = new MainWindow
        {
            DataContext = new MainWindowViewModel(updates, npxCache, logDrawer)
        };

        MainWindow = mainWindow;
        mainWindow.Show();

        // Deliberately not awaited: the window shows first and discovery fills in behind it.
        // AutoCheckOnLaunch is honoured inside UpdatesTabViewModel.InitializeAsync.
        _ = InitializeAsync(updates, npxCache, log);
    }

    private static async Task InitializeAsync(
        UpdatesTabViewModel updates,
        NpxCacheTabViewModel npxCache,
        IProgress<OperationLogEvent> log)
    {
        try
        {
            await npxCache.InitializeAsync().ConfigureAwait(true);
            await updates.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                string.Empty,
                $"Startup initialisation failed: {ex.Message}",
                IsError: true));
        }
    }
}
