namespace WinUpkeep.Tests.ViewModels;

using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class NpxCacheTabViewModelTests
{
    private readonly FakeNpxCacheService _cache = new();
    private InMemorySettingsRepository _settings = new();
    private readonly CollectingProgress<OperationLogEvent> _log = new();

    private NpxCacheTabViewModel CreateVm(IDialogService? dialogService = null) =>
        new(_cache, _settings, _log, dialogService);

    [Fact]
    public async Task Scan_PopulatesItemsSortedBySizeAndTotals()
    {
        _cache.ScanResults.Add(TestData.Npx("small", 1024, false, "cowsay@1.0.0"));
        _cache.ScanResults.Add(TestData.Npx("large", 2048, false, "typescript@5.0.0"));

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("large", vm.Items[0].Hash);
        Assert.Equal(3072, vm.TotalSizeBytes);
        Assert.Equal("3.0 KB", vm.TotalSizeDisplay);
    }

    [Fact]
    public async Task Scan_AppliesProtectedOverlayFromSettings()
    {
        _cache.ScanResults.Add(TestData.Npx("keepme", 512));
        _cache.ScanResults.Add(TestData.Npx("pruneme", 512));
        _settings = new InMemorySettingsRepository(new AppSettings(protectedNpxHashes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keepme" }));

        var vm = CreateVm();
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.Items.Single(i => i.Hash == "keepme").IsProtected);
        Assert.False(vm.Items.Single(i => i.Hash == "pruneme").IsProtected);
    }

    [Fact]
    public async Task Prune_PassesProtectedHashesAndMarksLockedRows()
    {
        _cache.ScanResults.Add(TestData.Npx("locked", 1024, isEmptyOrInvalid: true));
        _cache.PruneResult = new NpxPruneResult(DeletedCount: 1, LockedHashes: new[] { "locked" });
        _settings = new InMemorySettingsRepository(new AppSettings(protectedNpxHashes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keepme" }));

        var vm = CreateVm();
        await vm.InitializeAsync();
        await vm.PruneCommand.ExecuteAsync(null);

        Assert.NotNull(_cache.LastProtectedHashes);
        Assert.Contains("keepme", _cache.LastProtectedHashes);
        Assert.True(vm.Items.Single(i => i.Hash == "locked").IsLockedByRunningProcess);
        Assert.Equal(1, _cache.ScanCount);
    }

    [Fact]
    public async Task DeleteItem_Deleted_RemovesRowAndRecalculatesTotal()
    {
        _cache.ScanResults.Add(TestData.Npx("gone", 1024));
        _cache.ScanResults.Add(TestData.Npx("stays", 2048));

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single(i => i.Hash == "gone");

        await vm.DeleteItemCommand.ExecuteAsync(row);

        Assert.Single(vm.Items);
        Assert.Equal("stays", vm.Items[0].Hash);
        Assert.Equal(2048, vm.TotalSizeBytes);
        Assert.Contains("gone", _cache.DeletedHashes);
    }

    [Fact]
    public async Task DeleteItem_LockedInUse_KeepsRowAndMarksActive()
    {
        _cache.ScanResults.Add(TestData.Npx("busy", 1024));
        _cache.DeleteStatuses["busy"] = NpxDeleteStatus.LockedInUse;

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();

        await vm.DeleteItemCommand.ExecuteAsync(row);

        Assert.Single(vm.Items);
        Assert.True(row.IsLockedByRunningProcess);
        Assert.False(row.IsSelected);
    }

    [Fact]
    public async Task DeleteItem_Failed_KeepsRowAndLogsError()
    {
        _cache.ScanResults.Add(TestData.Npx("bad", 1024));
        _cache.DeleteStatuses["bad"] = NpxDeleteStatus.Failed;

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);

        await vm.DeleteItemCommand.ExecuteAsync(vm.Items.Single());

        Assert.Single(vm.Items);
        Assert.Contains(_log.Items, e => e.IsError);
    }

    [Fact]
    public async Task ToggleProtected_PersistsHashAndFlipsRow()
    {
        _cache.ScanResults.Add(TestData.Npx("abc", 1024));

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();

        await vm.ToggleProtectedCommand.ExecuteAsync(row);

        Assert.True(row.IsProtected);
        Assert.Contains("abc", _settings.Settings.ProtectedNpxHashes);
        Assert.Equal(1, _settings.SaveCount);

        await vm.ToggleProtectedCommand.ExecuteAsync(row);

        Assert.False(row.IsProtected);
        Assert.DoesNotContain("abc", _settings.Settings.ProtectedNpxHashes);
        Assert.Equal(2, _settings.SaveCount);
    }

    [Fact]
    public async Task DeleteItem_NotFound_RemovesRowAndLogsNotice()
    {
        _cache.ScanResults.Add(TestData.Npx("vanished", 1024));
        _cache.DeleteStatuses["vanished"] = NpxDeleteStatus.NotFound;

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);

        await vm.DeleteItemCommand.ExecuteAsync(vm.Items.Single());

        Assert.Empty(vm.Items);
        Assert.Equal(0, vm.TotalSizeBytes);
        Assert.Contains(_log.Items, e => e.Message.Contains("no longer exists"));
    }

    [Fact]
    public void ToggleProtected_IsDisabledWhileBusy()
    {
        var vm = CreateVm();
        Assert.True(vm.ToggleProtectedCommand.CanExecute(null));

        vm.IsBusy = true;

        Assert.False(vm.ToggleProtectedCommand.CanExecute(null));
    }

    [Fact]
    public void LogDrawer_StartsCollapsed()
    {
        var vm = new LogDrawerViewModel();

        Assert.False(vm.IsExpanded);
        Assert.False(vm.HasEntries);
    }

    [Fact]
    public async Task DeleteItem_LockedRow_DoesNotCallService()
    {
        _cache.ScanResults.Add(TestData.Npx("busy", 1024));

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();
        row.IsLockedByRunningProcess = true;

        await vm.DeleteItemCommand.ExecuteAsync(row);

        Assert.Empty(_cache.DeletedHashes);
        Assert.Single(vm.Items);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("in use"));
    }

    [Fact]
    public void FormatSize_CoversByteKilobyteAndMegabyteRanges()
    {
        Assert.Equal("512 B", NpxCacheItemViewModel.FormatSize(512));
        Assert.Equal("1.5 KB", NpxCacheItemViewModel.FormatSize(1536));
        Assert.Equal("2.0 MB", NpxCacheItemViewModel.FormatSize(2 * 1024 * 1024));
    }

    [Fact]
    public async Task ToggleProtected_WhenSettingsUpdateFails_DoesNotFlipRowAndLogsError()
    {
        _cache.ScanResults.Add(TestData.Npx("abc", 1024));

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();

        _settings.NextUpdateException = new IOException("settings locked");
        await vm.ToggleProtectedCommand.ExecuteAsync(row);

        Assert.False(row.IsProtected);
        Assert.DoesNotContain("abc", _settings.Settings.ProtectedNpxHashes);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("settings locked"));
    }

    [Fact]
    public async Task DeleteItem_WithDialogService_Confirmed_DeletesRow()
    {
        _cache.ScanResults.Add(TestData.Npx("gone", 1024));
        var dialog = new FakeDialogService(result: true);

        var vm = CreateVm(dialog);
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();

        await vm.DeleteItemCommand.ExecuteAsync(row);

        Assert.Equal(1, dialog.CallCount);
        Assert.Empty(vm.Items);
        Assert.Contains("gone", _cache.DeletedHashes);
    }

    [Fact]
    public async Task DeleteItem_WithDialogService_Cancelled_AbortsDelete()
    {
        _cache.ScanResults.Add(TestData.Npx("keep", 1024));
        var dialog = new FakeDialogService(result: false);

        var vm = CreateVm(dialog);
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();

        await vm.DeleteItemCommand.ExecuteAsync(row);

        Assert.Equal(1, dialog.CallCount);
        Assert.Single(vm.Items);
        Assert.Empty(_cache.DeletedHashes);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task DeleteItem_ProtectedOrNonEmpty_IncludesWarningInDialogMessage()
    {
        _cache.ScanResults.Add(TestData.Npx("prot", 1024, isEmptyOrInvalid: false, "typescript@5.0.0"));
        var dialog = new FakeDialogService(result: false);

        var vm = CreateVm(dialog);
        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Items.Single();
        row.IsProtected = true;

        await vm.DeleteItemCommand.ExecuteAsync(row);

        Assert.Equal(1, dialog.CallCount);
        Assert.NotNull(dialog.LastMessage);
        Assert.Contains("protected", dialog.LastMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("typescript@5.0.0", dialog.LastMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ScanAndPrune_WhenServiceThrows_LogsErrorAndClearsIsBusy()
    {
        var throwingService = new ThrowingNpxCacheService();
        var vm = new NpxCacheTabViewModel(throwingService, _settings, _log);

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("Cache scan failed: scan boom"));

        await vm.PruneCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("Prune failed: prune boom"));
    }

    [Fact]
    public async Task DeleteItem_NullRowEmptyEntryConfirmationAndException_HandlesAllPaths()
    {
        var dialog = new FakeDialogService(result: false);
        var vm = CreateVm(dialog);

        await vm.DeleteItemCommand.ExecuteAsync(null);
        Assert.Empty(_cache.DeletedHashes);
        Assert.Equal(0, dialog.CallCount);
        Assert.False(vm.IsBusy);

        _cache.ScanResults.Add(TestData.Npx("empty1", 512, isEmptyOrInvalid: true));
        await vm.ScanCommand.ExecuteAsync(null);
        var emptyRow = vm.Items.Single();

        await vm.DeleteItemCommand.ExecuteAsync(emptyRow);
        Assert.Equal(1, dialog.CallCount);
        Assert.Equal("Delete empty cache entry 'empty1' (512 B)?", dialog.LastMessage);
        Assert.Single(vm.Items);

        var throwingVm = new NpxCacheTabViewModel(new ThrowingNpxCacheService(), _settings, _log);
        await throwingVm.DeleteItemCommand.ExecuteAsync(emptyRow);
        Assert.False(throwingVm.IsBusy);
        Assert.Contains(_log.Items, e => e.IsError && e.Message.Contains("Delete failed: delete boom"));
    }

    [Fact]
    public async Task ToggleProtected_NullRow_IsNoOp()
    {
        var vm = CreateVm();
        await vm.ToggleProtectedCommand.ExecuteAsync(null);

        Assert.Equal(0, _settings.SaveCount);
        Assert.Empty(_log.Items);
    }

    [Fact]
    public void NpxCacheItemViewModel_FormatSizeGbAndPackagesDisplay_FormatsCorrectly()
    {
        Assert.Equal("1.0 GB", NpxCacheItemViewModel.FormatSize(1024L * 1024 * 1024));
        Assert.Equal("2.5 GB", NpxCacheItemViewModel.FormatSize((long)(2.5 * 1024 * 1024 * 1024)));

        var emptyItem = new NpxCacheItemViewModel(TestData.Npx("empty"));
        Assert.Equal("(no packages)", emptyItem.PackagesDisplay);

        var populatedItem = new NpxCacheItemViewModel(TestData.Npx("pkg", 1024, false, "cowsay@1.0.0", "tsx@4.0.0"));
        Assert.Equal("cowsay@1.0.0, tsx@4.0.0", populatedItem.PackagesDisplay);
    }

    [Fact]
    public async Task EmptyStateMessage_TransitionsAcrossInitialBusyAndScannedStates()
    {
        var vm = CreateVm();
        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        Assert.False(vm.HasScanned);
        Assert.Equal("Click Scan to inspect the local npx cache.", vm.EmptyStateMessage);

        vm.IsBusy = true;
        Assert.Equal("Scanning npx cache...", vm.EmptyStateMessage);
        Assert.Contains(nameof(NpxCacheTabViewModel.EmptyStateMessage), notified);

        notified.Clear();
        vm.IsBusy = false;
        Assert.Equal("Click Scan to inspect the local npx cache.", vm.EmptyStateMessage);

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.True(vm.HasScanned);
        Assert.Equal("No npx cache entries found", vm.EmptyStateMessage);
        Assert.Contains(nameof(NpxCacheTabViewModel.HasScanned), notified);
        Assert.Contains(nameof(NpxCacheTabViewModel.EmptyStateMessage), notified);
    }

    [Fact]
    public async Task Scan_WhenInitialScanThrows_KeepsHasScannedFalseAndSetsErrorMessage()
    {
        var vm = new NpxCacheTabViewModel(new ThrowingNpxCacheService(), _settings, _log);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.False(vm.HasScanned);
        Assert.Equal("Cache scan failed: scan boom", vm.ErrorMessage);
        Assert.Equal("Click Scan to inspect the local npx cache.", vm.EmptyStateMessage);
    }

    [Fact]
    public async Task ErrorMessage_PopulatedOnFailuresAndClearedOnSubsequentOperations()
    {
        _cache.ScanResults.Add(TestData.Npx("bad", 1024));
        _cache.DeleteStatuses["bad"] = NpxDeleteStatus.Failed;

        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);

        var row = vm.Items.Single();
        await vm.DeleteItemCommand.ExecuteAsync(row);
        Assert.Equal("Cache entry could not be deleted.", vm.ErrorMessage);

        // Null row guards must return early without clearing an existing inline error
        await vm.DeleteItemCommand.ExecuteAsync(null);
        Assert.Equal("Cache entry could not be deleted.", vm.ErrorMessage);
        await vm.ToggleProtectedCommand.ExecuteAsync(null);
        Assert.Equal("Cache entry could not be deleted.", vm.ErrorMessage);

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);

        _settings.NextUpdateException = new IOException("settings locked");
        await vm.ToggleProtectedCommand.ExecuteAsync(vm.Items.Single());
        Assert.Equal("Could not update protected status: settings locked", vm.ErrorMessage);

        await vm.ToggleProtectedCommand.ExecuteAsync(vm.Items.Single());
        Assert.Null(vm.ErrorMessage);

        row = vm.Items.Single();
        row.IsLockedByRunningProcess = true;
        await vm.DeleteItemCommand.ExecuteAsync(row);
        Assert.Equal($"Cache entry {row.Hash} is in use by a running process and cannot be deleted.", vm.ErrorMessage);

        await vm.PruneCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);

        var throwingVm = new NpxCacheTabViewModel(new ThrowingNpxCacheService(), _settings, _log);
        await throwingVm.PruneCommand.ExecuteAsync(null);
        Assert.Equal("Prune failed: prune boom", throwingVm.ErrorMessage);

        var unlockedRow = new NpxCacheItemViewModel(TestData.Npx("boom", 512));
        await throwingVm.DeleteItemCommand.ExecuteAsync(unlockedRow);
        Assert.Equal("Delete failed: delete boom", throwingVm.ErrorMessage);
    }

    [Fact]
    public async Task DeleteItem_RemovingLastItem_NotifiesEmptyStateMessage()
    {
        _cache.ScanResults.Add(TestData.Npx("only", 1024));
        var vm = CreateVm();
        await vm.ScanCommand.ExecuteAsync(null);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        await vm.DeleteItemCommand.ExecuteAsync(vm.Items.Single());

        Assert.Empty(vm.Items);
        Assert.Equal("No npx cache entries found", vm.EmptyStateMessage);
        Assert.Contains(nameof(NpxCacheTabViewModel.EmptyStateMessage), notified);
    }

    [Fact]
    public void NpxCacheItemViewModel_IsIdleCached_TransitionsAndNotifiesAcrossStates()
    {
        var idleItem = new NpxCacheItemViewModel(TestData.Npx("idle1", 1024, isEmptyOrInvalid: false, "tsx@4.0.0"));
        var notified = new List<string>();
        idleItem.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        Assert.True(idleItem.IsIdleCached);

        idleItem.IsProtected = true;
        Assert.False(idleItem.IsIdleCached);
        Assert.Contains(nameof(NpxCacheItemViewModel.IsIdleCached), notified);

        notified.Clear();
        idleItem.IsLockedByRunningProcess = true;
        Assert.False(idleItem.IsIdleCached);
        Assert.Contains(nameof(NpxCacheItemViewModel.IsIdleCached), notified);

        notified.Clear();
        idleItem.IsProtected = false;
        Assert.False(idleItem.IsIdleCached);
        Assert.Contains(nameof(NpxCacheItemViewModel.IsIdleCached), notified);

        notified.Clear();
        idleItem.IsLockedByRunningProcess = false;
        Assert.True(idleItem.IsIdleCached);
        Assert.Contains(nameof(NpxCacheItemViewModel.IsIdleCached), notified);

        var emptyItem = new NpxCacheItemViewModel(TestData.Npx("empty1", 0, isEmptyOrInvalid: true));
        Assert.False(emptyItem.IsIdleCached);
        emptyItem.IsProtected = true;
        Assert.False(emptyItem.IsIdleCached);
        emptyItem.IsProtected = false;
        Assert.False(emptyItem.IsIdleCached);
    }

    [Fact]
    public async Task Scan_LogsEntryCountAndTotalSizeSummary()
    {
        _cache.ScanResults.Add(TestData.Npx("only", 1024));
        var vm = CreateVm();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Contains(_log.Items, e => !e.IsError && e.Message == "Cache scan complete: 1 entry (1.0 KB).");

        _log.Items.Clear();
        _cache.ScanResults.Add(TestData.Npx("second", 2048));

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Contains(_log.Items, e => !e.IsError && e.Message == "Cache scan complete: 2 entries (3.0 KB).");
    }

    [Fact]
    public async Task Prune_LogsSummaryForEmptyAndNonEmptyResultsWithoutScanSummary()
    {
        _cache.PruneResult = new NpxPruneResult(DeletedCount: 0, LockedHashes: Array.Empty<string>());
        var vm = CreateVm();

        await vm.PruneCommand.ExecuteAsync(null);

        Assert.Contains(_log.Items, e => !e.IsError && e.Message == "Prune complete: no orphaned cache entries found.");
        Assert.DoesNotContain(_log.Items, e => e.Message.StartsWith("Cache scan complete:", StringComparison.Ordinal));

        _log.Items.Clear();
        _cache.ScanResults.Add(TestData.Npx("locked", 1024, isEmptyOrInvalid: true));
        _cache.PruneResult = new NpxPruneResult(DeletedCount: 2, LockedHashes: new[] { "locked" });

        await vm.PruneCommand.ExecuteAsync(null);

        Assert.Contains(_log.Items, e => !e.IsError && e.Message == "Prune complete: 2 pruned, 1 locked.");
        Assert.DoesNotContain(_log.Items, e => e.Message.StartsWith("Cache scan complete:", StringComparison.Ordinal));
    }

    private sealed class ThrowingNpxCacheService : INpxCacheService
    {
        public Task<IReadOnlyList<NpxCacheItem>> ScanCacheAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("scan boom");

        public Task<NpxPruneResult> PruneOrphanedAsync(
            IReadOnlySet<string>? protectedHashes = null,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("prune boom");

        public Task<NpxDeleteStatus> DeleteItemAsync(
            string hash,
            IProgress<OperationLogEvent>? progress = null,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("delete boom");
    }
}
