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
    private CancellationTokenSource? _startupCts;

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

        _startupCts = new CancellationTokenSource();
        mainWindow.Closed += (_, _) => CancelAndDisposeStartupCts();

        MainWindow = mainWindow;
        mainWindow.Show();

        // Deliberately not awaited: the window shows first and discovery fills in behind it.
        // AutoCheckOnLaunch is honoured inside UpdatesTabViewModel.InitializeAsync.
        _ = InitializeTabsAsync(updates, npxCache, log, _startupCts.Token);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CancelAndDisposeStartupCts();
        base.OnExit(e);
    }

    private void CancelAndDisposeStartupCts()
    {
        var cts = Interlocked.Exchange(ref _startupCts, null);
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    internal static async Task InitializeTabsAsync(
        UpdatesTabViewModel updates,
        NpxCacheTabViewModel npxCache,
        IProgress<OperationLogEvent> log,
        CancellationToken ct = default)
    {
        try
        {
            await npxCache.InitializeAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                string.Empty,
                $"NPX cache initialization failed: {ex.Message}",
                IsError: true));
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await updates.InitializeAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                string.Empty,
                $"Updates initialization failed: {ex.Message}",
                IsError: true));
        }
    }
}
