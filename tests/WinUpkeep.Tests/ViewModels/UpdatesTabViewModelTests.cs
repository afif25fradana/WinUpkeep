namespace WinUpkeep.Tests.ViewModels;

using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class UpdatesTabViewModelTests
{
    private readonly CollectingProgress<OperationLogEvent> _log = new();
    private readonly FakeElevatedExecutionService _elevated = new();

    private UpdatesTabViewModel CreateVm(
        IEnumerable<IUpdateDiscoveryService>? discovery = null,
        IEnumerable<IPackageExecutionService>? execution = null,
        InMemorySettingsRepository? settings = null,
        Func<bool>? isProcessElevated = null) =>
        new(
            (discovery ?? Array.Empty<IUpdateDiscoveryService>()).ToList(),
            (execution ?? Array.Empty<IPackageExecutionService>()).ToList(),
            _elevated,
            settings ?? new InMemorySettingsRepository(),
            _log,
            isProcessElevated: isProcessElevated);

    private static FakeUpdateDiscoveryService WinGetDiscovery(params PackageItem[] items) =>
        new(PackageSource.WinGet, _ => items);

    private static FakeUpdateDiscoveryService NpmDiscovery(params PackageItem[] items) =>
        new(PackageSource.NpmGlobal, _ => items);

    [Fact]
    public async Task CheckUpdates_PopulatesPackagesFromEveryEcosystem()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git")),
            NpmDiscovery(TestData.Npm("typescript"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Packages.Count);
        Assert.Equal(2, vm.VisiblePackages.Count);
        Assert.Null(vm.DiscoveryWarning);
    }

    [Fact]
    public async Task CheckUpdates_OneProviderThrows_LogsErrorAndKeepsOtherEcosystem()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            new FakeUpdateDiscoveryService(PackageSource.WinGet, _ => throw new InvalidOperationException("winget not found")),
            NpmDiscovery(TestData.Npm("typescript"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.Single(vm.Packages);
        Assert.Equal("typescript", vm.Packages[0].Id);
        Assert.NotNull(vm.DiscoveryWarning);
        Assert.Equal("Some ecosystems could not be checked (WinGet). See the log.", vm.DiscoveryWarning);
        Assert.DoesNotContain("Npm", vm.DiscoveryWarning);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("winget not found"));
    }

    [Fact]
    public async Task Initialize_AutoCheckOnLaunchPassesIncludeUnknownToDiscovery()
    {
        var discovery = WinGetDiscovery(TestData.WinGet("Git.Git"));
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: true,
            includeUnknownWinGet: true));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery }, settings: settings);
        await vm.InitializeAsync();

        Assert.Equal(1, discovery.CallCount);
        Assert.True(discovery.LastIncludeUnknown);
        Assert.Single(vm.Packages);
    }

    [Fact]
    public async Task Initialize_AutoCheckOff_SkipsDiscovery()
    {
        var discovery = WinGetDiscovery(TestData.WinGet("Git.Git"));
        var settings = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: false));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery }, settings: settings);
        await vm.InitializeAsync();

        Assert.Equal(0, discovery.CallCount);
        Assert.Empty(vm.Packages);
    }

    [Fact]
    public async Task CheckUpdates_IgnoredKeyFromSettings_StartsDimmedAndUnchecked()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Git.Git" }));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        }, settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Packages);
        Assert.True(row.IsIgnored);
        Assert.False(row.IsSelected);
    }

    [Fact]
    public async Task ShowIgnored_Toggle_ControlsVisibility()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Git.Git" }));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        }, settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.Empty(vm.VisiblePackages);

        vm.ShowIgnored = true;

        Assert.Single(vm.VisiblePackages);
    }

    [Fact]
    public async Task FilterText_NarrowsVisiblePackagesByIdOrName()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git", name: "Git"), TestData.WinGet("Microsoft.PowerToys", name: "PowerToys"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        vm.FilterText = "power";

        var row = Assert.Single(vm.VisiblePackages);
        Assert.Equal("Microsoft.PowerToys", row.Id);
    }

    [Fact]
    public async Task Ignore_UnchecksRowAndPersistsCompositeKey()
    {
        var settings = new InMemorySettingsRepository();
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        }, settings: settings);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Packages);

        await vm.IgnoreCommand.ExecuteAsync(row);

        Assert.True(row.IsIgnored);
        Assert.False(row.IsSelected);
        Assert.Empty(vm.VisiblePackages);
        Assert.Contains("WinGet:Git.Git", settings.Settings.IgnoredPackages);
        Assert.Equal(1, settings.SaveCount);
    }

    [Fact]
    public async Task Unignore_ReincludesRowAndRemovesKey()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Git.Git" }));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        }, settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Packages);

        await vm.UnignoreCommand.ExecuteAsync(row);

        Assert.False(row.IsIgnored);
        Assert.Single(vm.VisiblePackages);
        Assert.DoesNotContain("WinGet:Git.Git", settings.Settings.IgnoredPackages);
    }

    [Fact]
    public async Task SelectAll_SkipsIgnoredAndExplicitTargetRows()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Ignored.App" }));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(
                TestData.WinGet("Git.Git"),
                TestData.WinGet("Ignored.App"),
                TestData.WinGet("Discord.Discord", requiresExplicitTarget: true))
        }, settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        vm.ShowIgnored = true;
        Assert.Equal(3, vm.VisiblePackages.Count);

        foreach (var row in vm.Packages)
        {
            row.IsSelected = false;
        }

        Assert.False(vm.SelectAllState);
        Assert.True(vm.CanToggleSelectAll);

        vm.SelectAllState = true;

        Assert.True(vm.SelectAllState);
        Assert.True(vm.Packages.Single(r => r.Id == "Git.Git").IsSelected);
        Assert.False(vm.Packages.Single(r => r.Id == "Ignored.App").IsSelected);
        Assert.False(vm.Packages.Single(r => r.Id == "Discord.Discord").IsSelected);
    }

    [Fact]
    public async Task UpdateSelected_RunsEverySelectedRowAndAppliesStatuses()
    {
        var exec = new FakePackageExecutionService(PackageSource.WinGet, p => p.Id == "Bad.App"
            ? new UpgradeResult(PackageStatus.Failed, 2, "installer failed")
            : new UpgradeResult(PackageStatus.Success, 0));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git"), TestData.WinGet("Bad.App"))
            },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, exec.Invocations.Count);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "Git.Git").Status);

        var failed = vm.Packages.Single(r => r.Id == "Bad.App");
        Assert.Equal(PackageStatus.Failed, failed.Status);
        Assert.Equal("installer failed", failed.ErrorMessage);
    }

    [Fact]
    public async Task UpdateSelected_NoSelection_DoesNothing()
    {
        var exec = new FakePackageExecutionService(PackageSource.WinGet);
        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        vm.Packages[0].IsSelected = false;

        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Empty(exec.Invocations);
    }

    [Fact]
    public async Task UpdateSelected_RunsNpmSelfUpdateLast()
    {
        var exec = new FakePackageExecutionService(PackageSource.NpmGlobal);
        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                NpmDiscovery(TestData.Npm("npm"), TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, exec.Invocations.Count);
        Assert.Equal("typescript", exec.Invocations[0].Package.Id);
        Assert.Equal("npm", exec.Invocations[1].Package.Id);
    }

    [Fact]
    public async Task UpdateSelected_RunsNpmSelfUpdateAfterOtherEcosystems()
    {
        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet);
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git")),
                NpmDiscovery(TestData.Npm("npm"), TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { npmExec, winGetExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Equal(3, winGetExec.Invocations.Count + npmExec.Invocations.Count);
        Assert.Equal("npm", npmExec.Invocations[^1].Package.Id);
        Assert.Equal("typescript", npmExec.Invocations[0].Package.Id);
        Assert.Single(winGetExec.Invocations);
    }

    [Fact]
    public async Task UpdateSelected_MissingExecutionService_FailsRowLoudly()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Packages);
        Assert.Equal(PackageStatus.Failed, row.Status);
        Assert.Contains("No execution service", row.ErrorMessage);
        Assert.Contains(_log.Items, e => e.IsError);
    }

    [Fact]
    public async Task UpdateAllElevated_RoutesWinGetElevatedAndRunsNpmInProcess()
    {
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { npmExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Equal(1, _elevated.CallCount);
        var batch = Assert.Single(_elevated.Batches);
        Assert.Equal("Git.Git", Assert.Single(batch).Id);

        Assert.Equal("typescript", Assert.Single(npmExec.Invocations).Package.Id);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "Git.Git").Status);
    }

    [Fact]
    public async Task UpdateAllElevated_WorkerReturnsNoResult_MarksRowFailed()
    {
        _elevated.Handler = _ => null;

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Packages);
        Assert.Equal(PackageStatus.Failed, row.Status);
        Assert.Contains("no result", row.ErrorMessage);
    }

    [Fact]
    public async Task CheckUpdates_WhileBusy_IgnoresTheSecondRequest()
    {
        var gate = new TaskCompletionSource();
        var discovery = WinGetDiscovery(TestData.WinGet("Git.Git"));
        discovery.BeforeReturn = _ => gate.Task;

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery });

        var first = vm.CheckUpdatesCommand.ExecuteAsync(null);
        var second = vm.CheckUpdatesCommand.ExecuteAsync(null);
        gate.SetResult();

        await first;
        await second;

        Assert.Equal(1, discovery.CallCount);
        Assert.Single(vm.Packages);
    }

    [Fact]
    public async Task UpdateAllElevated_AllRowsCancelled_SkipsTheInProcessNpmPhase()
    {
        _elevated.Handler = _ => new UpgradeResult(PackageStatus.Cancelled, -1, "not available");
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { npmExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Empty(npmExec.Invocations);
        Assert.Equal(PackageStatus.Cancelled, vm.Packages.Single(r => r.Id == "Git.Git").Status);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("npm packages were skipped"));
    }

    [Fact]
    public async Task RetryInteractive_PassesInteractiveFlag()
    {
        var exec = new FakePackageExecutionService(PackageSource.WinGet);
        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Discord.Discord")) },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Packages);

        await vm.RetryInteractiveCommand.ExecuteAsync(row);

        Assert.True(Assert.Single(exec.Invocations).Interactive);
    }

    [Fact]
    public async Task Cancel_StopsRemainingPackagesInBatch()
    {
        UpdatesTabViewModel? vm = null;
        var exec = new FakePackageExecutionService(PackageSource.WinGet, _ =>
        {
            vm!.CancelCommand.Execute(null);
            return new UpgradeResult(PackageStatus.Success, 0);
        });

        vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("A.App"), TestData.WinGet("B.App"))
            },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Single(exec.Invocations);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "A.App").Status);
        Assert.Equal(PackageStatus.UpdateAvailable, vm.Packages.Single(r => r.Id == "B.App").Status);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ServiceThrowsCancellation_MarksRowCancelled()
    {
        var exec = new FakePackageExecutionService(PackageSource.WinGet, _ => throw new OperationCanceledException());

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Equal(PackageStatus.Cancelled, vm.Packages.Single().Status);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task UpdateSelected_UnexpectedException_MarksRowsFailedWithoutThrowing()
    {
        var exec = new FakePackageExecutionService(PackageSource.WinGet, _ => throw new InvalidOperationException("boom"));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            execution: new IPackageExecutionService[] { exec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        var row = vm.Packages.Single();
        Assert.Equal(PackageStatus.Failed, row.Status);
        Assert.Equal("boom", row.ErrorMessage);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("Batch aborted"));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task UpdateAllElevated_WorkerThrows_MarksRowFailedWithoutThrowing()
    {
        _elevated.Handler = _ => throw new InvalidOperationException("pipe broke");

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        var row = vm.Packages.Single();
        Assert.Equal(PackageStatus.Failed, row.Status);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("pipe broke"));
    }

    [Fact]
    public async Task CheckUpdates_PreservesManualDeselection()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("A.App"), TestData.WinGet("B.App"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        vm.Packages.Single(r => r.Id == "B.App").IsSelected = false;

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.True(vm.Packages.Single(r => r.Id == "A.App").IsSelected);
        Assert.False(vm.Packages.Single(r => r.Id == "B.App").IsSelected);
    }

    [Fact]
    public async Task IncludeUnknown_ToggleWhileBusy_PersistsWithoutSecondDiscovery()
    {
        UpdatesTabViewModel? vm = null;
        int calls = 0;

        var discovery = new FakeUpdateDiscoveryService(PackageSource.WinGet, _ =>
        {
            calls++;
            if (calls == 1)
            {
                vm!.IncludeUnknown = true;
            }

            return Array.Empty<PackageItem>();
        });

        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            includeUnknownWinGet: false));

        vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery }, settings: settings);
        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        if (vm.PendingRefresh is not null)
        {
            await vm.PendingRefresh;
        }

        Assert.NotNull(vm.PendingRefresh);
        Assert.Equal(1, calls);
        Assert.True(settings.Settings.IncludeUnknownWinGet);
        Assert.Contains(_log.Items, e => e.Message.Contains("next Check Updates"));
    }

    [Fact]
    public async Task IncludeUnknown_Toggle_PersistsAndRediscovers()
    {
        var discovery = WinGetDiscovery(TestData.WinGet("Git.Git"));
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            includeUnknownWinGet: false));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery }, settings: settings);
        await vm.InitializeAsync();
        Assert.Equal(0, discovery.CallCount);

        vm.IncludeUnknown = true;
        Assert.NotNull(vm.PendingRefresh);
        await vm.PendingRefresh!;

        Assert.True(settings.Settings.IncludeUnknownWinGet);
        Assert.Equal(1, settings.SaveCount);
        Assert.Equal(1, discovery.CallCount);
        Assert.True(discovery.LastIncludeUnknown);
    }

    [Fact]
    public async Task CheckUpdates_SetsIsBusyDuringDiscoveryAndClearsAfter()
    {
        bool busyDuringDiscovery = false;
        UpdatesTabViewModel? vm = null;

        var discovery = new FakeUpdateDiscoveryService(PackageSource.WinGet, _ =>
        {
            busyDuringDiscovery = vm!.IsBusy;
            return Array.Empty<PackageItem>();
        });

        vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.True(busyDuringDiscovery);
        Assert.False(vm.IsBusy);
        Assert.True(vm.CheckUpdatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task Ignore_WhenSettingsUpdateFails_DoesNotMutateRowAndLogsError()
    {
        var settings = new InMemorySettingsRepository();
        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            settings: settings);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Packages);

        settings.NextUpdateException = new IOException("settings locked");
        await vm.IgnoreCommand.ExecuteAsync(row);

        Assert.False(row.IsIgnored);
        Assert.Single(vm.VisiblePackages);
        Assert.DoesNotContain("WinGet:Git.Git", settings.Settings.IgnoredPackages);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("settings locked"));
    }

    [Fact]
    public async Task IncludeUnknown_WhenSettingsUpdateFails_RevertsToggleWithoutReEnteringAndLogsError()
    {
        var discovery = WinGetDiscovery(TestData.WinGet("Git.Git"));
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            includeUnknownWinGet: false));

        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery }, settings: settings);
        await vm.InitializeAsync();

        settings.NextUpdateException = new IOException("disk full");
        vm.IncludeUnknown = true;

        Assert.NotNull(vm.PendingRefresh);
        await vm.PendingRefresh!;

        Assert.False(vm.IncludeUnknown);
        Assert.False(settings.Settings.IncludeUnknownWinGet);
        Assert.Equal(0, discovery.CallCount);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("disk full"));
    }

    [Fact]
    public async Task Initialize_ForwardsCancellationTokenToDiscovery()
    {
        bool linkedCancelled = false;
        using var cts = new CancellationTokenSource();
        var spy = new TokenCapturingDiscoveryService(PackageSource.WinGet, ct =>
        {
            Assert.True(ct.CanBeCanceled);
            Assert.False(ct.IsCancellationRequested);
            cts.Cancel();
            linkedCancelled = ct.IsCancellationRequested;
        });
        var settings = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true));
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { spy }, settings: settings);

        await vm.InitializeAsync(cts.Token);

        Assert.Equal(1, spy.CallCount);
        Assert.True(linkedCancelled);
    }

    [Fact]
    public async Task Initialize_WhenCancelledDuringDiscovery_LogsCancellationAndClearsIsBusy()
    {
        using var cts = new CancellationTokenSource();
        var spy = new TokenCapturingDiscoveryService(PackageSource.WinGet, ct =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
        });
        var settings = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true));
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { spy }, settings: settings);

        await vm.InitializeAsync(cts.Token);

        Assert.Equal(1, spy.CallCount);
        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateAllElevated_ForwardsLiveStatusProgressDuringBatchAndSettlesFinalResult()
    {
        UpdatesTabViewModel? vm = null;
        PackageStatus? observedMidBatchStatus = null;
        string? observedMidBatchError = null;

        _elevated.BatchHandlerAsync = (packages, _, statusProgress, _) =>
        {
            Assert.NotNull(statusProgress);
            statusProgress!.Report(("Git.Git", PackageStatus.Failed, "transient error"));
            var row = vm!.Packages.Single(r => r.Id == "Git.Git");
            observedMidBatchStatus = row.Status;
            observedMidBatchError = row.ErrorMessage;

            IReadOnlyDictionary<string, UpgradeResult> result = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase)
            {
                ["Git.Git"] = new UpgradeResult(PackageStatus.Success, 0)
            };
            return Task.FromResult(result);
        };

        vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Equal(PackageStatus.Failed, observedMidBatchStatus);
        Assert.Equal("transient error", observedMidBatchError);

        var settled = vm.Packages.Single();
        Assert.Equal(PackageStatus.Success, settled.Status);
        Assert.Null(settled.ErrorMessage);
    }

    [Fact]
    public async Task UpdateAllElevated_DuplicateWinGetIds_UpdatesAllMatchingRowsWithoutThrowing()
    {
        UpdatesTabViewModel? vm = null;
        var midBatchStatuses = new List<PackageStatus>();

        _elevated.BatchHandlerAsync = (_, _, statusProgress, _) =>
        {
            Assert.NotNull(statusProgress);
            statusProgress!.Report(("git.git", PackageStatus.Installing, null));
            statusProgress.Report(("unknown.id", PackageStatus.Failed, "ignored"));
            midBatchStatuses.AddRange(vm!.Packages.Select(r => r.Status));

            IReadOnlyDictionary<string, UpgradeResult> result = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase)
            {
                ["Git.Git"] = new UpgradeResult(PackageStatus.Success, 0)
            };
            return Task.FromResult(result);
        };

        vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git", name: "Git A"), TestData.WinGet("git.git", name: "Git B"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Equal([PackageStatus.Installing, PackageStatus.Installing], midBatchStatuses);
        Assert.All(vm.Packages, row => Assert.Equal(PackageStatus.Success, row.Status));
    }

    [Fact]
    public async Task UpdateAllElevated_QueuedStatusProgressAfterCompletion_DoesNotOverwriteFinalStatus()
    {
        var previousContext = SynchronizationContext.Current;
        var queuedContext = new QueuedSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(queuedContext);
        try
        {
            _elevated.BatchHandlerAsync = (_, _, statusProgress, _) =>
            {
                Assert.NotNull(statusProgress);
                statusProgress!.Report(("Git.Git", PackageStatus.Installing, "stale-installing"));

                IReadOnlyDictionary<string, UpgradeResult> result = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Git.Git"] = new UpgradeResult(PackageStatus.Success, 0)
                };
                return Task.FromResult(result);
            };

            var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git"))
            });

            await vm.CheckUpdatesCommand.ExecuteAsync(null);
            await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

            queuedContext.DrainPostedCallbacks();

            var row = vm.Packages.Single();
            Assert.Equal(PackageStatus.Success, row.Status);
            Assert.Null(row.ErrorMessage);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [Fact]
    public async Task UpdateAllElevated_QueuedStatusProgressAfterThrow_DoesNotOverwriteFailureSettlement()
    {
        var previousContext = SynchronizationContext.Current;
        var queuedContext = new QueuedSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(queuedContext);
        try
        {
            _elevated.BatchHandlerAsync = (_, _, statusProgress, _) =>
            {
                Assert.NotNull(statusProgress);
                statusProgress!.Report(("Git.Git", PackageStatus.Success, null));
                return Task.FromException<IReadOnlyDictionary<string, UpgradeResult>>(new InvalidOperationException("pipe broke"));
            };

            var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git"))
            });

            await vm.CheckUpdatesCommand.ExecuteAsync(null);
            await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

            queuedContext.DrainPostedCallbacks();

            var row = vm.Packages.Single();
            Assert.Equal(PackageStatus.Failed, row.Status);
            Assert.Equal("pipe broke", row.ErrorMessage);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _posted = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_posted)
            {
                _posted.Enqueue((d, state));
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public void DrainPostedCallbacks()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (_posted)
                {
                    if (_posted.Count == 0)
                    {
                        return;
                    }

                    item = _posted.Dequeue();
                }

                item.Callback(item.State);
            }
        }
    }

    private sealed class TokenCapturingDiscoveryService(
        PackageSource source,
        Action<CancellationToken>? onDiscover = null) : IUpdateDiscoveryService
    {
        public PackageSource Source { get; } = source;
        public int CallCount { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
        {
            CallCount++;
            LastToken = ct;
            onDiscover?.Invoke(ct);
            return Task.FromResult<IReadOnlyList<PackageItem>>(Array.Empty<PackageItem>());
        }
    }

    [Fact]
    public async Task Cancel_WhileCheckUpdatesRunning_CancelsDiscoveryAndLogsCancellation()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new BlockingDiscoveryService(PackageSource.WinGet, started);
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery });

        var checkTask = vm.CheckUpdatesCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);

        await checkTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsBusy);
        Assert.False(vm.CancelCommand.CanExecute(null));
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Cancel_WhileInitializeAutoCheckRunningWithCancelableToken_CancelsDiscoveryAndLogsCancellation()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new BlockingDiscoveryService(PackageSource.WinGet, started);
        var settings = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: true));
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery }, settings: settings);
        using var cts = new CancellationTokenSource();

        var initTask = vm.InitializeAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);

        await initTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsBusy);
        Assert.False(vm.CancelCommand.CanExecute(null));
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IsBusy_DisablesActionCommandsAndEnablesCancelCommand()
    {
        var vm = CreateVm();
        var row = new PackageItemViewModel(TestData.WinGet("Git.Git"));
        vm.Packages.Add(row);
        vm.VisiblePackages.Add(row);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        Assert.False(vm.CancelCommand.CanExecute(null));
        Assert.True(vm.CanToggleSelectAll);
        Assert.True(vm.RetryInteractiveCommand.CanExecute(vm.Packages[0]));
        Assert.True(vm.IgnoreCommand.CanExecute(vm.Packages[0]));
        Assert.True(vm.UnignoreCommand.CanExecute(vm.Packages[0]));

        vm.IsBusy = true;

        Assert.True(vm.CancelCommand.CanExecute(null));
        Assert.False(vm.CanToggleSelectAll);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);
        Assert.False(vm.RetryInteractiveCommand.CanExecute(vm.Packages[0]));
        Assert.False(vm.IgnoreCommand.CanExecute(vm.Packages[0]));
        Assert.False(vm.UnignoreCommand.CanExecute(vm.Packages[0]));
        Assert.False(vm.UpdateSelectedCommand.CanExecute(null));
        Assert.False(vm.UpdateAllElevatedCommand.CanExecute(null));

        notified.Clear();
        vm.IsBusy = false;

        Assert.True(vm.CanToggleSelectAll);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);
    }

    [Fact]
    public void UpdateCommands_CanExecuteReflectsSelectionAndBusyState()
    {
        var vm = CreateVm();
        Assert.False(vm.UpdateSelectedCommand.CanExecute(null));
        Assert.False(vm.UpdateAllElevatedCommand.CanExecute(null));

        var row = new PackageItemViewModel(TestData.WinGet("Git.Git"));
        vm.Packages.Add(row);

        Assert.True(vm.UpdateSelectedCommand.CanExecute(null));
        Assert.True(vm.UpdateAllElevatedCommand.CanExecute(null));

        row.IsSelected = false;

        Assert.False(vm.UpdateSelectedCommand.CanExecute(null));
        Assert.False(vm.UpdateAllElevatedCommand.CanExecute(null));
    }

    [Fact]
    public async Task UpdateAllElevated_WhenAnyWinGetCancelled_SkipsNpmPackages()
    {
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);
        var elevated = new FakeElevatedExecutionService
        {
            Handler = pkg => string.Equals(pkg.Id, "WinGet.Cancelled", StringComparison.OrdinalIgnoreCase)
                ? new UpgradeResult(PackageStatus.Cancelled, -1, "Cancelled")
                : new UpgradeResult(PackageStatus.Success, 0)
        };

        var vm = new UpdatesTabViewModel(
            new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("WinGet.Success"), TestData.WinGet("WinGet.Cancelled")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            new IPackageExecutionService[] { npmExec },
            elevated,
            new InMemorySettingsRepository(),
            _log);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Empty(npmExec.Invocations);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("npm packages were skipped", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckUpdates_DuplicateCompositeKeysInPackages_DoesNotThrowOrStickIsBusy()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        var first = new PackageItemViewModel(TestData.WinGet("Git.Git", name: "Git A")) { IsSelected = true };
        var second = new PackageItemViewModel(TestData.WinGet("git.git", name: "Git B")) { IsSelected = false };
        vm.Packages.Add(first);
        vm.Packages.Add(second);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.False(vm.IsBusy);
        var row = Assert.Single(vm.Packages);
        Assert.False(row.IsSelected);
    }

    [Fact]
    public async Task CancelActiveOperation_WhileCheckUpdatesRunning_CancelsOperationAndClearsIsBusy()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new BlockingDiscoveryService(PackageSource.WinGet, started);
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery });

        var checkTask = vm.CheckUpdatesCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.CancelActiveOperation();
        vm.CancelActiveOperation(); // Safe if called multiple times

        await checkTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
        vm.CancelActiveOperation(); // Safe after disposal
    }

    private sealed class BlockingDiscoveryService(
        PackageSource source,
        TaskCompletionSource started) : IUpdateDiscoveryService
    {
        public PackageSource Source { get; } = source;

        public async Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return Array.Empty<PackageItem>();
        }
    }

    [Fact]
    public async Task RetryInteractive_NullRowAndMissingService_HandlesSafely()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        _log.Items.Clear();
        await vm.RetryInteractiveCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
        Assert.Empty(_log.Items);

        var row = Assert.Single(vm.Packages);
        await vm.RetryInteractiveCommand.ExecuteAsync(row);

        Assert.Equal(PackageStatus.Failed, row.Status);
        Assert.Contains("No execution service", row.ErrorMessage);
        Assert.Contains(_log.Items, e => e.IsError && e.PackageId == "Git.Git");
    }

    [Fact]
    public async Task UpdateAllElevated_EmptySelectionAndNpmOnlySelection_HandlesCorrectly()
    {
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);
        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { NpmDiscovery(TestData.Npm("typescript")) },
            execution: new IPackageExecutionService[] { npmExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var npmRow = Assert.Single(vm.Packages);

        npmRow.IsSelected = false;
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);
        Assert.Equal(0, _elevated.CallCount);
        Assert.Empty(npmExec.Invocations);

        npmRow.IsSelected = true;
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);
        Assert.Equal(0, _elevated.CallCount);
        Assert.Single(npmExec.Invocations);
        Assert.Equal(PackageStatus.Success, npmRow.Status);
    }

    [Fact]
    public async Task UpdateAllElevated_NonCancelledWinGetFailure_StillRunsNpmPackages()
    {
        _elevated.Handler = _ => new UpgradeResult(PackageStatus.Failed, 1, "winget failed");
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { npmExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Equal(PackageStatus.Failed, vm.Packages.Single(r => r.Id == "Git.Git").Status);
        Assert.Single(npmExec.Invocations);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "typescript").Status);
    }

    [Fact]
    public async Task UpdateAllElevated_WhenCancelledMidElevation_SettlesInstallingCancelledAndSkipsNpm()
    {
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);
        UpdatesTabViewModel? vm = null;

        _elevated.BatchHandlerAsync = async (_, _, _, ct) =>
        {
            vm!.CancelCommand.Execute(null);
            await Task.Delay(Timeout.Infinite, ct);
            return new Dictionary<string, UpgradeResult>();
        };

        vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { npmExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Equal(PackageStatus.Cancelled, vm.Packages.Single(r => r.Id == "Git.Git").Status);
        Assert.Equal(PackageStatus.UpdateAvailable, vm.Packages.Single(r => r.Id == "typescript").Status);
        Assert.Empty(npmExec.Invocations);
        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task IgnoreAndUnignore_NullRowAndUnignorePersistenceFailure_HandlesSafely()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Git.Git" }));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        await vm.IgnoreCommand.ExecuteAsync(null);
        await vm.UnignoreCommand.ExecuteAsync(null);
        Assert.Equal(0, settings.SaveCount);

        var row = Assert.Single(vm.Packages);
        settings.NextUpdateException = new IOException("unignore locked");
        await vm.UnignoreCommand.ExecuteAsync(row);

        Assert.True(row.IsIgnored);
        Assert.Empty(vm.VisiblePackages);
        Assert.Contains("WinGet:Git.Git", settings.Settings.IgnoredPackages);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("unignore locked"));
    }

    [Fact]
    public void PackagesCollectionChanged_RemoveAndReset_UnsubscribesRemovedRows()
    {
        var vm = CreateVm();
        var hasSelectionEvents = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdatesTabViewModel.HasSelection))
            {
                hasSelectionEvents++;
            }
        };

        var row1 = new PackageItemViewModel(TestData.WinGet("Git.Git")) { IsSelected = true };
        vm.Packages.Add(row1);
        Assert.True(vm.HasSelection);

        vm.Packages.Remove(row1);
        Assert.False(vm.HasSelection);
        int eventsAfterRemove = hasSelectionEvents;

        row1.IsSelected = false;
        row1.IsSelected = true;
        Assert.False(vm.HasSelection);
        Assert.Equal(eventsAfterRemove, hasSelectionEvents);

        var row2 = new PackageItemViewModel(TestData.WinGet("Microsoft.PowerToys")) { IsSelected = true };
        vm.Packages.Add(row2);
        Assert.True(vm.HasSelection);

        vm.Packages.Clear();
        Assert.False(vm.HasSelection);
        int eventsAfterReset = hasSelectionEvents;

        row2.IsSelected = false;
        row2.IsSelected = true;
        Assert.False(vm.HasSelection);
        Assert.Equal(eventsAfterReset, hasSelectionEvents);
    }

    [Fact]
    public async Task CheckUpdates_MultiProviderFailure_SetsAndResetsDiscoveryWarning()
    {
        bool shouldFail = true;
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            new FakeUpdateDiscoveryService(PackageSource.WinGet, _ => shouldFail ? throw new InvalidOperationException("wg err") : new[] { TestData.WinGet("Git.Git") }),
            new FakeUpdateDiscoveryService(PackageSource.NpmGlobal, _ => shouldFail ? throw new InvalidOperationException("npm err") : new[] { TestData.Npm("typescript") })
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.Equal("Some ecosystems could not be checked (WinGet, NpmGlobal). See the log.", vm.DiscoveryWarning);

        shouldFail = false;
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.Null(vm.DiscoveryWarning);
        Assert.Equal(2, vm.Packages.Count);
    }

    [Fact]
    public void CancelActiveOperation_WhenNoBatchRunning_DoesNotThrow()
    {
        var vm = CreateVm();
        vm.CancelActiveOperation();
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task EmptyStateMessage_TracksBeforeScanBusyAndCleanEmptyScan()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { WinGetDiscovery() });
        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        Assert.False(vm.HasScanned);
        Assert.Equal("Click Check Updates to scan for available updates.", vm.EmptyStateMessage);

        vm.IsBusy = true;
        Assert.Equal("Checking for updates...", vm.EmptyStateMessage);
        Assert.Contains(nameof(UpdatesTabViewModel.EmptyStateMessage), notified);

        notified.Clear();
        vm.IsBusy = false;
        Assert.Equal("Click Check Updates to scan for available updates.", vm.EmptyStateMessage);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.HasScanned);
        Assert.Equal("Everything is up to date", vm.EmptyStateMessage);
        Assert.Contains(nameof(UpdatesTabViewModel.HasScanned), notified);
        Assert.Contains(nameof(UpdatesTabViewModel.EmptyStateMessage), notified);
    }

    [Fact]
    public async Task CheckUpdates_WhenInitialScanCancelled_LeavesHasScannedFalse()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new BlockingDiscoveryService(PackageSource.WinGet, started);
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[] { discovery });

        var checkTask = vm.CheckUpdatesCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.CancelCommand.Execute(null);
        await checkTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsBusy);
        Assert.False(vm.HasScanned);
        Assert.Equal("Click Check Updates to scan for available updates.", vm.EmptyStateMessage);
    }

    [Fact]
    public async Task EmptyStateMessage_WhenDiscoveryFailsWithNoPackages_ShowsWarningMessage()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            new FakeUpdateDiscoveryService(PackageSource.WinGet, _ => throw new InvalidOperationException("winget failed"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.True(vm.HasScanned);
        Assert.Empty(vm.Packages);
        Assert.False(string.IsNullOrWhiteSpace(vm.DiscoveryWarning));
        Assert.Equal("Update discovery encountered errors. See the warning above or open the log.", vm.EmptyStateMessage);
    }

    [Fact]
    public async Task EmptyStateMessage_DistinguishesFilterIgnoredAndShowIgnoredEdgeCases()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Git.Git" }));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.Single(vm.Packages);
        Assert.Empty(vm.VisiblePackages);
        Assert.Equal("All discovered updates are ignored. Toggle Show Ignored to view them.", vm.EmptyStateMessage);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        vm.FilterText = "no-such-pkg";
        Assert.Equal("No packages match the current filter.", vm.EmptyStateMessage);
        Assert.Contains(nameof(UpdatesTabViewModel.EmptyStateMessage), notified);

        notified.Clear();
        vm.FilterText = string.Empty;
        vm.ShowIgnored = true;
        Assert.Single(vm.VisiblePackages);
        Assert.Contains(nameof(UpdatesTabViewModel.EmptyStateMessage), notified);

        vm.VisiblePackages.Clear();
        Assert.Equal("No matching updates found.", vm.EmptyStateMessage);

        notified.Clear();
        vm.Packages.Clear();
        Assert.Equal("Everything is up to date", vm.EmptyStateMessage);
        Assert.Contains(nameof(UpdatesTabViewModel.EmptyStateMessage), notified);
    }

    [Fact]
    public async Task SelectionSummary_TracksEmptySelectionTogglesFilterAndShowIgnoredWithoutInflation()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Ignored.App" }));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(
                    TestData.WinGet("Git.Git", name: "Git"),
                    TestData.WinGet("Microsoft.PowerToys", name: "PowerToys"),
                    TestData.WinGet("Ignored.App", name: "Ignored App"))
            },
            settings: settings);

        Assert.Equal(string.Empty, vm.SelectionSummary);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        Assert.Equal("2 of 2 selected", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        vm.Packages.Single(p => p.Id == "Git.Git").IsSelected = false;
        Assert.Equal("1 of 2 selected", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        vm.ShowIgnored = true;
        Assert.Equal("1 of 2 selected", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        vm.FilterText = "power";
        Assert.Equal("1 of 2 selected (1 shown)", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        vm.FilterText = "   ";
        Assert.Equal("1 of 2 selected", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        vm.Packages.Clear();
        Assert.Equal(string.Empty, vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);
    }

    [Fact]
    public async Task SelectionSummary_AllIgnoredReturnsEmptyAndIgnoreUnignoreOnUncheckedRowNotifies()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(autoCheckOnLaunch: false));
        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(
                    TestData.WinGet("Git.Git", name: "Git"),
                    TestData.WinGet("Discord.Discord", name: "Discord", requiresExplicitTarget: true, status: PackageStatus.ManualUpgradeRequired))
            },
            settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        var git = vm.Packages.Single(p => p.Id == "Git.Git");
        var discord = vm.Packages.Single(p => p.Id == "Discord.Discord");
        Assert.False(discord.IsSelected);
        Assert.Equal("1 of 2 selected", vm.SelectionSummary);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        // Ignore an already-unchecked manual row; IsSelected does not change, so IsIgnored must notify SelectionSummary
        await vm.IgnoreCommand.ExecuteAsync(discord);
        Assert.Equal("1 of 1 selected", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        await vm.IgnoreCommand.ExecuteAsync(git);
        Assert.Equal(string.Empty, vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        notified.Clear();
        await vm.UnignoreCommand.ExecuteAsync(discord);
        Assert.Equal("0 of 1 selected", vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);

        // Direct row.IsIgnored mutation without ApplyFilter must still raise SelectionSummary
        notified.Clear();
        discord.IsIgnored = true;
        Assert.Equal(string.Empty, vm.SelectionSummary);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectionSummary), notified);
    }

    [Fact]
    public async Task SelectAllState_EmptyOrNoEligibleVisibleRows_IsFalseDisabledAndSetterIsNoOp()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Ignored.App" }));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(
                    TestData.WinGet("Ignored.App"),
                    TestData.WinGet("Discord.Discord", requiresExplicitTarget: true))
            },
            settings: settings);

        Assert.False(vm.SelectAllState);
        Assert.False(vm.CanToggleSelectAll);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        vm.SelectAllState = true;
        Assert.False(vm.SelectAllState);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        vm.ShowIgnored = true;
        Assert.Equal(2, vm.VisiblePackages.Count);

        Assert.False(vm.SelectAllState);
        Assert.False(vm.CanToggleSelectAll);

        notified.Clear();
        vm.SelectAllState = true;

        Assert.False(vm.SelectAllState);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.All(vm.Packages, r => Assert.False(r.IsSelected));
    }

    [Fact]
    public async Task SelectAllState_WhenIsBusy_SetterIsNoOpAndPreservesSelection()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"), TestData.WinGet("Microsoft.PowerToys"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var git = vm.Packages.Single(p => p.Id == "Git.Git");
        var powerToys = vm.Packages.Single(p => p.Id == "Microsoft.PowerToys");
        git.IsSelected = false;
        powerToys.IsSelected = false;

        vm.IsBusy = true;
        Assert.False(vm.CanToggleSelectAll);
        Assert.False(vm.SelectAllState);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        vm.SelectAllState = true;

        Assert.False(vm.SelectAllState);
        Assert.False(git.IsSelected);
        Assert.False(powerToys.IsSelected);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);

        vm.IsBusy = false;
        git.IsSelected = true;
        powerToys.IsSelected = true;
        vm.IsBusy = true;

        vm.SelectAllState = false;

        Assert.True(vm.SelectAllState);
        Assert.True(git.IsSelected);
        Assert.True(powerToys.IsSelected);
    }

    [Fact]
    public async Task SelectAllState_TransitionsFalseNullTrue_AndLeavesExplicitTargetUntouched()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Ignored.App" }));

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(
                    TestData.WinGet("Git.Git", name: "Git"),
                    TestData.WinGet("Microsoft.PowerToys", name: "PowerToys"),
                    TestData.WinGet("Discord.Discord", name: "Discord", requiresExplicitTarget: true),
                    TestData.WinGet("Ignored.App", name: "Ignored"))
            },
            settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        vm.ShowIgnored = true;

        var git = vm.Packages.Single(p => p.Id == "Git.Git");
        var powerToys = vm.Packages.Single(p => p.Id == "Microsoft.PowerToys");
        var discord = vm.Packages.Single(p => p.Id == "Discord.Discord");
        var ignored = vm.Packages.Single(p => p.Id == "Ignored.App");

        Assert.True(vm.CanToggleSelectAll);
        Assert.True(vm.SelectAllState);

        discord.IsSelected = true;
        Assert.True(vm.SelectAllState);

        vm.SelectAllState = false;

        Assert.False(git.IsSelected);
        Assert.False(powerToys.IsSelected);
        Assert.True(discord.IsSelected);
        Assert.False(ignored.IsSelected);
        Assert.False(vm.SelectAllState);
        Assert.True(vm.HasSelection);
        Assert.Equal("1 of 3 selected", vm.SelectionSummary);

        discord.IsSelected = false;
        git.IsSelected = true;
        Assert.Null(vm.SelectAllState);

        // IsThreeState="False" CheckBox clicks from Indeterminate (null) invoke the setter with false;
        // setter must resolve SelectAllState != true -> select all eligible visible rows (null -> true).
        vm.SelectAllState = false;

        Assert.True(vm.SelectAllState);
        Assert.True(git.IsSelected);
        Assert.True(powerToys.IsSelected);
        Assert.False(discord.IsSelected);
        Assert.False(ignored.IsSelected);

        vm.SelectAllState = false;

        Assert.False(vm.SelectAllState);
        Assert.False(git.IsSelected);
        Assert.False(powerToys.IsSelected);
    }

    [Fact]
    public async Task SelectAllState_AndCanToggleSelectAll_ReactToFilterShowIgnoredRowChangesAndCheckUpdates()
    {
        var settings = new InMemorySettingsRepository(new AppSettings(
            autoCheckOnLaunch: false,
            ignoredPackages: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WinGet:Ignored.App" }));

        var items = new[]
        {
            TestData.WinGet("Git.Git", name: "Git"),
            TestData.WinGet("Microsoft.PowerToys", name: "PowerToys"),
            TestData.WinGet("Discord.Discord", name: "Discord", requiresExplicitTarget: true),
            TestData.WinGet("Ignored.App", name: "Ignored")
        };

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                new FakeUpdateDiscoveryService(PackageSource.WinGet, _ => items)
            },
            settings: settings);

        await vm.InitializeAsync();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        var git = vm.Packages.Single(p => p.Id == "Git.Git");
        var powerToys = vm.Packages.Single(p => p.Id == "Microsoft.PowerToys");
        powerToys.IsSelected = false;

        Assert.Null(vm.SelectAllState);
        Assert.True(vm.CanToggleSelectAll);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        vm.FilterText = "git";
        Assert.True(vm.SelectAllState);
        Assert.True(vm.CanToggleSelectAll);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);

        notified.Clear();
        vm.FilterText = "discord";
        Assert.False(vm.SelectAllState);
        Assert.False(vm.CanToggleSelectAll);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);

        vm.FilterText = string.Empty;
        Assert.Null(vm.SelectAllState);
        Assert.True(vm.CanToggleSelectAll);

        notified.Clear();
        powerToys.IsSelected = true;
        Assert.True(vm.SelectAllState);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.True(vm.HasSelection);
        Assert.Equal("2 of 3 selected", vm.SelectionSummary);

        notified.Clear();
        vm.ShowIgnored = true;
        Assert.True(vm.SelectAllState);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);

        // Direct row.IsIgnored mutation must notify both SelectAllState and CanToggleSelectAll
        powerToys.IsSelected = false;
        git.IsIgnored = true;
        notified.Clear();
        powerToys.IsIgnored = true;
        Assert.False(vm.SelectAllState);
        Assert.False(vm.CanToggleSelectAll);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);

        // Refresh via CheckUpdatesCommand updates both properties
        items = new[] { TestData.WinGet("Microsoft.VisualStudioCode", name: "VS Code") };
        notified.Clear();
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.SelectAllState);
        Assert.True(vm.CanToggleSelectAll);
        Assert.Contains(nameof(UpdatesTabViewModel.SelectAllState), notified);
        Assert.Contains(nameof(UpdatesTabViewModel.CanToggleSelectAll), notified);
    }

    [Fact]
    public async Task CheckUpdates_CleanScan_LogsSummary()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git")),
            NpmDiscovery(TestData.Npm("typescript"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        var summary = Assert.Single(_log.Items, e => e.Message.StartsWith("Update scan complete:", StringComparison.Ordinal));
        Assert.False(summary.IsError);
        Assert.Contains("2 updates", summary.Message);
    }

    [Fact]
    public async Task CheckUpdates_SingleUpdate_LogsSingularSummary()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            WinGetDiscovery(TestData.WinGet("Git.Git"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        var summary = Assert.Single(_log.Items, e => e.Message.StartsWith("Update scan complete:", StringComparison.Ordinal));
        Assert.False(summary.IsError);
        Assert.Contains("1 update ", summary.Message);
    }

    [Fact]
    public async Task CheckUpdates_PartialFailure_LogsErrorSummary()
    {
        var vm = CreateVm(discovery: new IUpdateDiscoveryService[]
        {
            new FakeUpdateDiscoveryService(PackageSource.WinGet, _ => throw new InvalidOperationException("winget missing")),
            NpmDiscovery(TestData.Npm("typescript"))
        });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);

        var summary = Assert.Single(_log.Items, e => e.Message.StartsWith("Update scan finished with errors:", StringComparison.Ordinal));
        Assert.True(summary.IsError);
        Assert.Contains("WinGet", summary.Message);
    }

    [Fact]
    public async Task UpdateAllElevated_UserScopeRequired_StandardUser_RetriesOnlyUserScopePackagesNonElevatedThenRunsNpm()
    {
        _elevated.Handler = pkg => pkg.Id switch
        {
            "Spotify.Spotify" => new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D)."),
            "Bad.App" => new UpgradeResult(PackageStatus.Failed, 1, "installer error"),
            _ => new UpgradeResult(PackageStatus.Success, 0)
        };

        var executionOrder = new List<string>();
        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet, pkg =>
        {
            executionOrder.Add($"winget:{pkg.Id}");
            return new UpgradeResult(PackageStatus.Success, 0);
        });
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal, pkg =>
        {
            executionOrder.Add($"npm:{pkg.Id}");
            return new UpgradeResult(PackageStatus.Success, 0);
        });

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Git.Git"), TestData.WinGet("Spotify.Spotify"), TestData.WinGet("Bad.App")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { winGetExec, npmExec },
            isProcessElevated: () => false);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Equal(1, _elevated.CallCount);
        Assert.Equal(3, Assert.Single(_elevated.Batches).Count);

        var invocation = Assert.Single(winGetExec.Invocations);
        Assert.Equal("Spotify.Spotify", invocation.Package.Id);
        Assert.False(invocation.Interactive);

        var spotify = vm.Packages.Single(r => r.Id == "Spotify.Spotify");
        Assert.Equal(PackageStatus.Success, spotify.Status);
        Assert.Null(spotify.ErrorMessage);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "Git.Git").Status);
        Assert.Equal(PackageStatus.Failed, vm.Packages.Single(r => r.Id == "Bad.App").Status);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "typescript").Status);
        Assert.Equal(["winget:Spotify.Spotify", "npm:typescript"], executionOrder);
        Assert.Contains(_log.Items, e =>
            !e.IsError &&
            e.Message == "Retrying 1 user-scope WinGet package(s) without elevation...");
    }

    [Fact]
    public async Task UpdateAllElevated_UserScopeRequired_StandardUser_FallbackStillUserScope_PreservesStatusAndRunsNpm()
    {
        _elevated.Handler = _ => new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D).");
        var winGetExec = new FakePackageExecutionService(
            PackageSource.WinGet,
            _ => new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D)."));
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Spotify.Spotify")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { winGetExec, npmExec },
            isProcessElevated: () => false);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Single(winGetExec.Invocations);
        var spotify = vm.Packages.Single(r => r.Id == "Spotify.Spotify");
        Assert.Equal(PackageStatus.UserScopeRequired, spotify.Status);
        Assert.Equal("Requires non-admin run (0x8A15007D).", spotify.ErrorMessage);
        Assert.Single(npmExec.Invocations);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "typescript").Status);
    }

    [Fact]
    public async Task UpdateAllElevated_UserScopeRequired_ProcessAlreadyElevated_SkipsRetrySetsActionableMessageAndRunsNpm()
    {
        _elevated.Handler = _ => new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D).");
        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet);
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Spotify.Spotify")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { winGetExec, npmExec },
            isProcessElevated: () => true);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Empty(winGetExec.Invocations);
        var spotify = vm.Packages.Single(r => r.Id == "Spotify.Spotify");
        Assert.Equal(PackageStatus.UserScopeRequired, spotify.Status);
        Assert.Equal("Relaunch as standard user (0x8A15007D).", spotify.ErrorMessage);
        Assert.Contains(_log.Items, e =>
            !e.IsError &&
            e.Message == "Skipped non-elevated retry for 1 user-scope package(s) because WinUpkeep is running as Administrator (0x8A15007D). Relaunch WinUpkeep as a standard user to update them.");

        Assert.Single(npmExec.Invocations);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "typescript").Status);
    }

    [Fact]
    public async Task UpdateAllElevated_UserScopeRequired_CancelledBetweenFallbackPackages_SettlesRemainingCancelledAndSkipsNpm()
    {
        _elevated.Handler = _ => new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D).");

        UpdatesTabViewModel? vm = null;
        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet, pkg =>
        {
            vm!.CancelCommand.Execute(null);
            return new UpgradeResult(PackageStatus.Success, 0);
        });
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("A.UserPkg"), TestData.WinGet("B.UserPkg")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { winGetExec, npmExec },
            isProcessElevated: () => false);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Single(winGetExec.Invocations);
        Assert.Equal(PackageStatus.Success, vm.Packages.Single(r => r.Id == "A.UserPkg").Status);

        var second = vm.Packages.Single(r => r.Id == "B.UserPkg");
        Assert.Equal(PackageStatus.Cancelled, second.Status);
        Assert.Equal("Operation cancelled by user.", second.ErrorMessage);

        Assert.Empty(npmExec.Invocations);
        Assert.Equal(PackageStatus.UpdateAvailable, vm.Packages.Single(r => r.Id == "typescript").Status);
        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message == "Operation cancelled by user.");
    }

    [Fact]
    public async Task UpdateAllElevated_UserScopeRequired_ExecutionReturnsCancelledOnSingleFallback_SkipsNpm()
    {
        _elevated.Handler = _ => new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D).");

        UpdatesTabViewModel? vm = null;
        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet, _ =>
        {
            vm!.CancelCommand.Execute(null);
            return new UpgradeResult(PackageStatus.Cancelled, -1, "Operation cancelled by user.");
        });
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("Spotify.Spotify")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { winGetExec, npmExec },
            isProcessElevated: () => false);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        var spotify = vm.Packages.Single(r => r.Id == "Spotify.Spotify");
        Assert.Equal(PackageStatus.Cancelled, spotify.Status);
        Assert.Empty(npmExec.Invocations);
        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message == "Operation cancelled by user.");
    }

    [Fact]
    public async Task UpdateAllElevated_MixedUserScopeAndCancelledInElevatedBatch_SkipsFallbackAndSkipsNpm()
    {
        _elevated.Handler = pkg => pkg.Id == "User.Pkg"
            ? new UpgradeResult(PackageStatus.UserScopeRequired, unchecked((int)0x8A15007D), "Requires non-admin run (0x8A15007D).")
            : new UpgradeResult(PackageStatus.Cancelled, -1, "Cancelled");

        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet);
        var npmExec = new FakePackageExecutionService(PackageSource.NpmGlobal);

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[]
            {
                WinGetDiscovery(TestData.WinGet("User.Pkg"), TestData.WinGet("Cancelled.Pkg")),
                NpmDiscovery(TestData.Npm("typescript"))
            },
            execution: new IPackageExecutionService[] { winGetExec, npmExec },
            isProcessElevated: () => false);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllElevatedCommand.ExecuteAsync(null);

        Assert.Empty(winGetExec.Invocations);
        Assert.Empty(npmExec.Invocations);
        Assert.Equal(PackageStatus.UserScopeRequired, vm.Packages.Single(r => r.Id == "User.Pkg").Status);
        Assert.Equal(PackageStatus.Cancelled, vm.Packages.Single(r => r.Id == "Cancelled.Pkg").Status);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("npm packages were skipped"));
    }

    [Fact]
    public async Task UpdateSelected_WhileIsBusy_IsIgnoredWithoutOverwritingBatchState()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var winGetExec = new FakePackageExecutionService(PackageSource.WinGet);
        CancellationToken capturedCt = default;

        _elevated.BatchHandlerAsync = async (_, _, _, ct) =>
        {
            capturedCt = ct;
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new Dictionary<string, UpgradeResult>();
        };

        var vm = CreateVm(
            discovery: new IUpdateDiscoveryService[] { WinGetDiscovery(TestData.WinGet("Git.Git")) },
            execution: new IPackageExecutionService[] { winGetExec });

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var firstBatch = vm.UpdateAllElevatedCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Empty(winGetExec.Invocations);
        Assert.True(vm.IsBusy);
        Assert.False(capturedCt.IsCancellationRequested);

        vm.CancelCommand.Execute(null);
        await firstBatch.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(capturedCt.IsCancellationRequested);
        Assert.False(vm.IsBusy);
        Assert.Equal(1, _elevated.CallCount);
    }
}
