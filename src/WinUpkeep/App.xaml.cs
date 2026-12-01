using System.IO;
using System.Windows;
using System.Windows.Threading;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Ipc;
using WinUpkeep.Presentation.Services;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Presentation.Views;
using Wpf.Ui;

namespace WinUpkeep;

public partial class App : Application
{
    private CancellationTokenSource? _startupCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var settingsRepository = new JsonSettingsRepository();
        var processRunner = new ProcessRunner();

        var logDrawer = new LogDrawerViewModel();

        // Created here, on the UI thread, so every report is marshalled by Progress<T>
        IProgress<OperationLogEvent> log = new Progress<OperationLogEvent>(logDrawer.Append);

        var contentDialogService = new ContentDialogService();
        var dialogService = new ContentDialogConfirmationService(contentDialogService);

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
            new PipeServer(),
            settingsRepository,
            log);

        var npxCache = new NpxCacheTabViewModel(new NpxCacheService(processRunner), settingsRepository, log, dialogService);

        var mainWindow = new MainWindow
        {
            DataContext = new MainWindowViewModel(updates, npxCache, logDrawer)
        };
        contentDialogService.SetDialogHost(mainWindow.RootContentDialog);

        _startupCts = new CancellationTokenSource();
        mainWindow.Closed += (_, _) => CancelAndDisposeStartupCts();

        MainWindow = mainWindow;
        mainWindow.Show();

        // Deliberately not awaited: the window shows first and discovery fills in behind it.
        // AutoCheckOnLaunch is honoured inside UpdatesTabViewModel.InitializeAsync.
        _ = InitializeTabsAsync(updates, npxCache, log, _startupCts.Token, settingsRepository);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        CancelAndDisposeStartupCts();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) =>
        WriteCrashLog("DispatcherUnhandledException", e.Exception);

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        WriteCrashLog("AppDomain.UnhandledException", e.ExceptionObject as Exception);

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);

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
        CancellationToken ct = default,
        JsonSettingsRepository? settingsRepository = null)
    {
        if (settingsRepository is not null)
        {
            try
            {
                await settingsRepository.LoadSettingsAsync(log, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }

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

    internal static void WriteCrashLog(string source, Exception? exception, string? crashLogPath = null)
    {
        string path = !string.IsNullOrWhiteSpace(crashLogPath)
            ? crashLogPath
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinUpkeep",
                "crash.log");

        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string entry =
                $"[{DateTimeOffset.UtcNow:O}] {source}{Environment.NewLine}" +
                $"{exception?.ToString() ?? "(no exception details)"}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(path, entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Last-resort handler: avoid throwing while reporting an unhandled crash
        }
    }
}
