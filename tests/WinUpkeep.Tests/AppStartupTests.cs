namespace WinUpkeep.Tests;

using System.Collections;
using System.IO;
using System.Resources;
using System.Runtime.ExceptionServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Presentation.Views;
using WinUpkeep.Tests.Fakes;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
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

    [Fact]
    public async Task InitializeTabsAsync_WhenSettingsRepositoryThrows_LogsErrorAndStillInitializesTabs()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winupkeep-settings-acl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "user_settings.json");
        await File.WriteAllTextAsync(settingsPath, "{}");

        var currentUser = WindowsIdentity.GetCurrent().User!;
        var denyRule = new FileSystemAccessRule(currentUser, FileSystemRights.ReadData, AccessControlType.Deny);
        var fileInfo = new FileInfo(settingsPath);
        var security = fileInfo.GetAccessControl();
        security.AddAccessRule(denyRule);
        fileInfo.SetAccessControl(security);

        try
        {
            var log = new CollectingProgress<OperationLogEvent>();
            var discovery = new FakeUpdateDiscoveryService(PackageSource.WinGet);
            var repo = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true));
            var updates = new UpdatesTabViewModel(
                new IUpdateDiscoveryService[] { discovery },
                Array.Empty<IPackageExecutionService>(),
                new FakeElevatedExecutionService(),
                repo,
                log);
            var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), repo, log);

            await App.InitializeTabsAsync(
                updates,
                npxCache,
                log,
                CancellationToken.None,
                new JsonSettingsRepository(settingsPath));

            Assert.Equal(1, discovery.CallCount);
            Assert.Contains(log.Items, e => e.IsError && e.Message.StartsWith("Settings load failed:", StringComparison.Ordinal));
        }
        finally
        {
            var restore = fileInfo.GetAccessControl();
            restore.RemoveAccessRule(denyRule);
            fileInfo.SetAccessControl(restore);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RunStartupInitializationAsync_CancelWhileRunning_CancelsWithoutDisposingUntilFinished()
    {
        var log = new CollectingProgress<OperationLogEvent>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new GatedDiscoveryService(started, release.Task);
        var repo = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true));

        var updates = new UpdatesTabViewModel(
            new IUpdateDiscoveryService[] { discovery },
            Array.Empty<IPackageExecutionService>(),
            new FakeElevatedExecutionService(),
            repo,
            log);
        var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), repo, log);

        using var startupCts = new CancellationTokenSource();
        bool referenceCleared = false;

        var runTask = App.RunStartupInitializationAsync(
            updates,
            npxCache,
            log,
            startupCts,
            () => referenceCleared = true);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        App.CancelStartupCts(startupCts);
        Assert.True(startupCts.IsCancellationRequested);
        Assert.False(referenceCleared);
        _ = startupCts.Token.WaitHandle; // Not yet disposed while task is still unwinding

        App.CancelStartupCts(startupCts); // Repeated cancel does not throw
        release.TrySetResult();

        await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(referenceCleared);
        Assert.Throws<ObjectDisposedException>(() => _ = startupCts.Token.WaitHandle);
        App.CancelStartupCts(startupCts); // Safe after disposal
    }

    private sealed class GatedDiscoveryService(TaskCompletionSource started, Task release) : IUpdateDiscoveryService
    {
        public PackageSource Source => PackageSource.WinGet;

        public async Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
        {
            started.TrySetResult();
            await release.WaitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            return Array.Empty<PackageItem>();
        }
    }

    [Fact]
    public async Task InitializeTabsAsync_WithValidSettingsRepository_InitializesBothTabsWithoutErrors()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winupkeep-settings-ok-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "user_settings.json");
        await File.WriteAllTextAsync(settingsPath, "{\"autoCheckOnLaunch\":false}");

        try
        {
            var log = new CollectingProgress<OperationLogEvent>();
            var discovery = new FakeUpdateDiscoveryService(PackageSource.WinGet);
            var tabRepo = new InMemorySettingsRepository(new AppSettings(
                autoCheckOnLaunch: true,
                protectedNpxHashes: ["keephash"]));

            var updates = new UpdatesTabViewModel(
                new IUpdateDiscoveryService[] { discovery },
                Array.Empty<IPackageExecutionService>(),
                new FakeElevatedExecutionService(),
                tabRepo,
                log);
            var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), tabRepo, log);
            npxCache.Items.Add(new NpxCacheItemViewModel(TestData.Npx("keephash")));

            await App.InitializeTabsAsync(
                updates,
                npxCache,
                log,
                CancellationToken.None,
                new JsonSettingsRepository(settingsPath));

            Assert.True(npxCache.Items[0].IsProtected);
            Assert.Equal(1, discovery.CallCount);
            Assert.DoesNotContain(log.Items, e => e.IsError);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InitializeTabsAsync_WhenCancelledDuringUpdatesInitialize_ReturnsCleanlyWithoutLoggingError()
    {
        var log = new CollectingProgress<OperationLogEvent>();
        using var cts = new CancellationTokenSource();

        var npxRepo = new InMemorySettingsRepository(new AppSettings(protectedNpxHashes: ["abc123"]));
        var cancellingUpdatesRepo = new CancellingLoadSettingsRepository(cts);

        var updates = new UpdatesTabViewModel(
            Array.Empty<IUpdateDiscoveryService>(),
            Array.Empty<IPackageExecutionService>(),
            new FakeElevatedExecutionService(),
            cancellingUpdatesRepo,
            log);

        var npxCache = new NpxCacheTabViewModel(new FakeNpxCacheService(), npxRepo, log);
        npxCache.Items.Add(new NpxCacheItemViewModel(TestData.Npx("abc123")));

        await App.InitializeTabsAsync(updates, npxCache, log, cts.Token);

        Assert.True(npxCache.Items[0].IsProtected);
        Assert.Empty(log.Items);
    }

    [Fact]
    public void WriteCrashLog_NullExceptionAndUnwritablePath_HandlesSafely()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winupkeep-crash-null-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var crashLogPath = Path.Combine(tempDir, "crash.log");
        var blockingFile = Path.Combine(tempDir, "not-a-directory");
        File.WriteAllText(blockingFile, "occupied");

        try
        {
            App.WriteCrashLog("AppDomain.UnhandledException", null, crashLogPath);
            Assert.True(File.Exists(crashLogPath));
            var content = File.ReadAllText(crashLogPath);
            Assert.Contains("AppDomain.UnhandledException", content);
            Assert.Contains("(no exception details)", content);

            // Parent path is a regular file, causing Directory.CreateDirectory to throw IOException.
            App.WriteCrashLog("DispatcherUnhandledException", new InvalidOperationException("ignored"), Path.Combine(blockingFile, "crash.log"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void WriteCrashLog_ConcurrentWrites_PreservesAllEntriesWithoutDropping()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winupkeep-crash-concurrent-{Guid.NewGuid():N}");
        var crashLogPath = Path.Combine(tempDir, "crash.log");

        try
        {
            const int totalEntries = 50;
            Parallel.For(0, totalEntries, i =>
            {
                App.WriteCrashLog($"ConcurrentSource-{i:D2}", new InvalidOperationException($"ConcurrentError-{i:D2}"), crashLogPath);
            });

            Assert.True(File.Exists(crashLogPath));
            var content = File.ReadAllText(crashLogPath);
            for (int i = 0; i < totalEntries; i++)
            {
                Assert.Contains($"ConcurrentSource-{i:D2}", content, StringComparison.Ordinal);
                Assert.Contains($"ConcurrentError-{i:D2}", content, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class CancellingLoadSettingsRepository(CancellationTokenSource cts) : ISettingsRepository
    {
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default)
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new AppSettings());
        }

        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;

        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> mutator, CancellationToken ct = default) =>
            Task.FromResult(mutator(new AppSettings()));
    }

    private static readonly object StaLock = new();
    private static Dispatcher? _staDispatcher;

    private static T RunOnStaThread<T>(Func<T> action)
    {
        Dispatcher dispatcher;
        lock (StaLock)
        {
            if (_staDispatcher is null)
            {
                using var ready = new ManualResetEventSlim(false);
                Dispatcher? created = null;
                var thread = new Thread(() =>
                {
                    created = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                })
                {
                    IsBackground = true
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait();
                _staDispatcher = created!;
            }

            dispatcher = _staDispatcher;
        }

        Exception? caught = null;
        T? result = default;
        dispatcher.Invoke(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });

        if (caught is not null)
        {
            ExceptionDispatchInfo.Capture(caught).Throw();
        }

        return result!;
    }

    private static App EnsureAppLoaded()
    {
        if (Application.Current is App existing)
        {
            return existing;
        }

        var app = new App();
        app.InitializeComponent();
        return app;
    }

    [Fact]
    public void EmbeddedAppIcon_ContainsFive32BppFrames()
    {
        using var resourceStream = typeof(App).Assembly.GetManifestResourceStream("WinUpkeep.g.resources");
        Assert.NotNull(resourceStream);

        using var reader = new ResourceReader(resourceStream);
        Stream? icoStream = null;
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is string key && string.Equals(key, "assets/winupkeep.ico", StringComparison.OrdinalIgnoreCase))
            {
                if (entry.Value is Stream rawStream)
                {
                    var buffer = new MemoryStream();
                    rawStream.CopyTo(buffer);
                    buffer.Position = 0;
                    icoStream = buffer;
                }
                break;
            }
        }

        Assert.NotNull(icoStream);
        using (icoStream)
        {
            var decoder = new IconBitmapDecoder(
                icoStream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            Assert.Equal(5, decoder.Frames.Count);
            var widths = decoder.Frames.Select(f => f.PixelWidth).OrderBy(w => w).ToArray();
            Assert.Equal(new[] { 16, 24, 32, 48, 256 }, widths);
            Assert.All(decoder.Frames, frame =>
            {
                Assert.Equal(frame.PixelWidth, frame.PixelHeight);
                Assert.Equal(32, frame.Format.BitsPerPixel);
            });
        }
    }

    [Theory]
    [InlineData(1.0, 16)]
    [InlineData(1.25, 24)]
    [InlineData(1.5, 24)]
    [InlineData(2.0, 32)]
    [InlineData(20.0, 256)]
    [InlineData(0.0, 16)]
    [InlineData(double.NaN, 16)]
    public void SelectTitleBarIconFrame_SelectsSmallestFrameAtOrAboveTargetDpiOrLargestFallback(double dpiScaleX, int expectedPixelWidth)
    {
        var frames = new[] { 256, 16, 48, 24, 32 }
            .Select(size => BitmapFrame.Create(BitmapSource.Create(
                size,
                size,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                new byte[size * size * 4],
                size * 4)))
            .ToArray();

        var selected = MainWindow.SelectTitleBarIconFrame(frames, dpiScaleX);
        Assert.Equal(expectedPixelWidth, selected.PixelWidth);
    }

    [Fact]
    public void SelectTitleBarIconFrame_NullOrEmptyFrames_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MainWindow.SelectTitleBarIconFrame(null!, 1.0));
        Assert.Throws<ArgumentException>(() => MainWindow.SelectTitleBarIconFrame(Array.Empty<BitmapFrame>(), 1.0));
    }

    [Fact]
    public void AppResources_ToolTipStyleInheritsControlsDictionaryAndSetsVariableFont()
    {
        RunOnStaThread(() =>
        {
            var app = EnsureAppLoaded();

            var controlsDict = Assert.Single(app.Resources.MergedDictionaries.OfType<ControlsDictionary>());
            Assert.True(controlsDict.Contains(typeof(ToolTip)));

            var localDict = Assert.Single(
                app.Resources.MergedDictionaries,
                d => d is not ThemesDictionary && d is not ControlsDictionary);
            var style = Assert.IsType<Style>(localDict[typeof(ToolTip)]);
            Assert.NotNull(style.BasedOn);
            Assert.NotNull(style.BasedOn.BasedOn);

            var fontSetter = style.Setters
                .OfType<Setter>()
                .FirstOrDefault(s => s.Property == Control.FontFamilyProperty);
            Assert.NotNull(fontSetter);

            var fontFamily = Assert.IsType<FontFamily>(fontSetter.Value);
            Assert.Equal("Segoe UI Variable Text, Segoe UI", fontFamily.Source);

            var toolTip = new ToolTip { Content = "1.0.0 -> 2.0.0" };
            Assert.Same(style, toolTip.TryFindResource(typeof(ToolTip)));
            return true;
        });
    }

    [Fact]
    public void TabularNumeralAlignment_EqualizesDigitWidths()
    {
        var (tabular11111, tabular88888, normal11111, normal88888, hasVariableText) = RunOnStaThread(() =>
        {
            bool variableInstalled = Fonts.SystemFontFamilies.Any(
                f => string.Equals(f.Source, "Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase));

            static double Measure(string text, FontNumeralAlignment alignment)
            {
                var tb = new TextBlock
                {
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = 14,
                    Text = text
                };
                Typography.SetNumeralAlignment(tb, alignment);
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return tb.DesiredSize.Width;
            }

            return (
                Measure("11111", FontNumeralAlignment.Tabular),
                Measure("88888", FontNumeralAlignment.Tabular),
                Measure("11111", FontNumeralAlignment.Normal),
                Measure("88888", FontNumeralAlignment.Normal),
                variableInstalled);
        });

        Assert.Equal(tabular88888, tabular11111, precision: 2);
        if (hasVariableText)
        {
            Assert.True(normal11111 < normal88888);
        }
    }

    [Theory]
    [InlineData(ApplicationTheme.Dark)]
    [InlineData(ApplicationTheme.Light)]
    public void CustomDataGridColumnHeaders_MatchDefaultFluentHeaderStyle(ApplicationTheme theme)
    {
        var result =
            RunOnStaThread(() =>
            {
                var app = EnsureAppLoaded();
                var defaultHeaderStyle = Assert.IsType<Style>(app.TryFindResource("DefaultDataGridColumnHeaderStyle"));
                var originalThemesDict = app.Resources.MergedDictionaries.OfType<ThemesDictionary>().FirstOrDefault();

                try
                {
                    var updatesView = new UpdatesView();
                    var npxView = new NpxCacheView();

                    if (theme == ApplicationTheme.Light)
                    {
                        var lightUri = new Uri("pack://application:,,,/Wpf.Ui;component/Resources/Theme/Light.xaml");
                        updatesView.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = lightUri });
                        npxView.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = lightUri });
                    }

                    updatesView.Measure(new Size(1000, 600));
                    updatesView.Arrange(new Rect(0, 0, 1000, 600));
                    updatesView.UpdateLayout();

                    npxView.Measure(new Size(1000, 600));
                    npxView.Arrange(new Rect(0, 0, 1000, 600));
                    npxView.UpdateLayout();

                    var updatesGrid = FindVisualDescendant<Wpf.Ui.Controls.DataGrid>(updatesView)
                        ?? throw new InvalidOperationException("DataGrid not found in UpdatesView.");
                    var npxGrid = FindVisualDescendant<Wpf.Ui.Controls.DataGrid>(npxView)
                        ?? throw new InvalidOperationException("DataGrid not found in NpxCacheView.");

                    var updatesHeaders = FindVisualDescendants<DataGridColumnHeader>(updatesGrid)
                        .Where(h => h.Column is not null)
                        .OrderBy(h => h.Column.DisplayIndex)
                        .ToList();
                    var npxHeaders = FindVisualDescendants<DataGridColumnHeader>(npxGrid)
                        .Where(h => h.Column is not null)
                        .OrderBy(h => h.Column.DisplayIndex)
                        .ToList();

                    Assert.True(updatesHeaders.Count >= 2, $"Expected >=2 UpdatesView column headers, found {updatesHeaders.Count}.");
                    Assert.True(npxHeaders.Count >= 2, $"Expected >=2 NpxCacheView column headers, found {npxHeaders.Count}.");

                    var u0 = updatesHeaders[0];
                    var u1 = updatesHeaders[1];
                    var n0 = npxHeaders[0];
                    var n1 = npxHeaders[1];

                    u0.ApplyTemplate();
                    u1.ApplyTemplate();
                    n0.ApplyTemplate();
                    n1.ApplyTemplate();

                    static bool HasAeroHeaderBorder(DataGridColumnHeader header) =>
                        FindVisualDescendants<DependencyObject>(header)
                            .Any(d => string.Equals(d.GetType().FullName, "Microsoft.Windows.Themes.DataGridHeaderBorder", StringComparison.Ordinal));

                    return (
                        U0Bg: u0.Background?.ToString() ?? "<null>",
                        U1Bg: u1.Background?.ToString() ?? "<null>",
                        U0InnerBg: FindVisualDescendant<Border>(u0)?.Background?.ToString() ?? "<null>",
                        U1InnerBg: FindVisualDescendant<Border>(u1)?.Background?.ToString() ?? "<null>",
                        U0Border: u0.BorderThickness,
                        U0Padding: u0.Padding,
                        U0HAlign: u0.HorizontalContentAlignment,
                        U0VAlign: u0.VerticalContentAlignment,
                        U0TextBrush: u0.TryFindResource("TextFillColorPrimaryBrush")?.ToString() ?? "<null>",
                        U0BasedOnDefault: ReferenceEquals(u0.Style?.BasedOn, defaultHeaderStyle),
                        U0SameTemplate: ReferenceEquals(u0.Template, u1.Template),
                        U0Aero: HasAeroHeaderBorder(u0),
                        N1Bg: n1.Background?.ToString() ?? "<null>",
                        N0Bg: n0.Background?.ToString() ?? "<null>",
                        N1InnerBg: FindVisualDescendant<Border>(n1)?.Background?.ToString() ?? "<null>",
                        N0InnerBg: FindVisualDescendant<Border>(n0)?.Background?.ToString() ?? "<null>",
                        N1Border: n1.BorderThickness,
                        N1Padding: n1.Padding,
                        N1HAlign: n1.HorizontalContentAlignment,
                        N1TextBrush: n1.TryFindResource("TextFillColorPrimaryBrush")?.ToString() ?? "<null>",
                        N1BasedOnDefault: ReferenceEquals(n1.Style?.BasedOn, defaultHeaderStyle),
                        N1SameTemplate: ReferenceEquals(n1.Template, n0.Template),
                        N1Aero: HasAeroHeaderBorder(n1));
                }
                finally
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(
                        DispatcherPriority.ApplicationIdle,
                        new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);

                    if (originalThemesDict is not null &&
                        app.Resources.MergedDictionaries.Count > 0 &&
                        !ReferenceEquals(app.Resources.MergedDictionaries[0], originalThemesDict))
                    {
                        app.Resources.MergedDictionaries[0] = originalThemesDict;
                    }
                }
            });

        string expectedTextBrush = theme == ApplicationTheme.Dark ? "#FFFFFFFF" : "#E4000000";

        Assert.False(result.U0Aero, $"Theme={theme}: UpdatesView selection column header fell back to Aero2 DataGridHeaderBorder.");
        Assert.True(result.U0BasedOnDefault, $"Theme={theme}: UpdatesView selection column header style must inherit from DefaultDataGridColumnHeaderStyle.");
        Assert.True(result.U0SameTemplate, $"Theme={theme}: UpdatesView selection column header template must match Fluent column header template.");
        Assert.Equal("#00FFFFFF", result.U0Bg);
        Assert.Equal(result.U1Bg, result.U0Bg);
        Assert.Equal("#00FFFFFF", result.U0InnerBg);
        Assert.Equal(result.U1InnerBg, result.U0InnerBg);
        Assert.Equal(new Thickness(0), result.U0Border);
        Assert.Equal(new Thickness(0), result.U0Padding);
        Assert.Equal(HorizontalAlignment.Center, result.U0HAlign);
        Assert.Equal(VerticalAlignment.Center, result.U0VAlign);
        Assert.Equal(expectedTextBrush, result.U0TextBrush);

        Assert.False(result.N1Aero, $"Theme={theme}: NpxCacheView Size column header fell back to Aero2 DataGridHeaderBorder.");
        Assert.True(result.N1BasedOnDefault, $"Theme={theme}: NpxCacheView Size column header style must inherit from DefaultDataGridColumnHeaderStyle.");
        Assert.True(result.N1SameTemplate, $"Theme={theme}: NpxCacheView Size column header template must match Fluent column header template.");
        Assert.Equal("#00FFFFFF", result.N1Bg);
        Assert.Equal(result.N0Bg, result.N1Bg);
        Assert.Equal("#00FFFFFF", result.N1InnerBg);
        Assert.Equal(result.N0InnerBg, result.N1InnerBg);
        Assert.Equal(new Thickness(0), result.N1Border);
        Assert.Equal(new Thickness(13, 0, 12, 0), result.N1Padding);
        Assert.Equal(HorizontalAlignment.Right, result.N1HAlign);
        Assert.Equal(expectedTextBrush, result.N1TextBrush);
    }

    private static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        return FindVisualDescendants<T>(root).FirstOrDefault();
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in FindVisualDescendants<T>(child))
            {
                yield return nested;
            }
        }
    }
}
