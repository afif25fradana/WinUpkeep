namespace WinUpkeep.Presentation.ViewModels;

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed partial class NpxCacheTabViewModel : ObservableObject
{
    private readonly INpxCacheService _cacheService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IProgress<OperationLogEvent> _log;
    private readonly IDialogService? _dialogService;

    private AppSettings _settings = new();

    public NpxCacheTabViewModel(
        INpxCacheService cacheService,
        ISettingsRepository settingsRepository,
        IProgress<OperationLogEvent> log,
        IDialogService? dialogService = null)
    {
        _cacheService = cacheService ?? throw new ArgumentNullException(nameof(cacheService));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dialogService = dialogService;
    }

    public ObservableCollection<NpxCacheItemViewModel> Items { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(ScanCommand),
        nameof(PruneCommand),
        nameof(DeleteItemCommand),
        nameof(ToggleProtectedCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalSizeDisplay))]
    private long _totalSizeBytes;

    public string TotalSizeDisplay => NpxCacheItemViewModel.FormatSize(TotalSizeBytes);

    private bool CanRun => !IsBusy;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _settings = await _settingsRepository.LoadSettingsAsync(ct).ConfigureAwait(true);

        foreach (var item in Items)
        {
            item.IsProtected = _settings.ProtectedNpxHashes.Contains(item.Hash);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            await LoadItemsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, $"Cache scan failed: {ex.Message}", IsError: true));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task PruneAsync()
    {
        IsBusy = true;
        try
        {
            var protectedHashes = new HashSet<string>(_settings.ProtectedNpxHashes, StringComparer.OrdinalIgnoreCase);
            var result = await _cacheService.PruneOrphanedAsync(protectedHashes, _log).ConfigureAwait(true);

            await LoadItemsAsync().ConfigureAwait(true);

            foreach (var hash in result.LockedHashes)
            {
                var row = Items.FirstOrDefault(i => string.Equals(i.Hash, hash, StringComparison.OrdinalIgnoreCase));
                if (row is not null)
                {
                    row.IsLockedByRunningProcess = true;
                    row.IsSelected = false;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, $"Prune failed: {ex.Message}", IsError: true));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task DeleteItemAsync(NpxCacheItemViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.IsLockedByRunningProcess)
        {
            _log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                row.Hash,
                "Entry is in use by a running process; close it before deleting.",
                IsError: true));
            return;
        }

        if (_dialogService is not null)
        {
            string message = row.IsProtected || !row.IsEmptyOrInvalid
                ? $"Warning: {(row.IsProtected ? "this entry is protected" : "this entry is not empty")} ({row.PackagesDisplay}, {row.TotalSizeDisplay}). Delete cache entry '{row.Hash}'?"
                : $"Delete empty cache entry '{row.Hash}' ({row.TotalSizeDisplay})?";

            bool confirmed = await _dialogService.ConfirmAsync(
                "Delete npx Cache Entry",
                message,
                primaryButtonText: "Delete",
                closeButtonText: "Cancel").ConfigureAwait(true);

            if (!confirmed)
            {
                return;
            }
        }

        IsBusy = true;
        try
        {
            var status = await _cacheService.DeleteItemAsync(row.Hash, _log).ConfigureAwait(true);

            switch (status)
            {
                case NpxDeleteStatus.Deleted:
                    Items.Remove(row);
                    RecalculateTotal();
                    break;

                case NpxDeleteStatus.LockedInUse:
                    row.IsLockedByRunningProcess = true;
                    row.IsSelected = false;
                    break;

                case NpxDeleteStatus.NotFound:
                    Items.Remove(row);
                    RecalculateTotal();
                    _log.Report(new OperationLogEvent(DateTime.UtcNow, row.Hash, "Cache entry no longer exists on disk."));
                    break;

                case NpxDeleteStatus.Failed:
                    _log.Report(new OperationLogEvent(DateTime.UtcNow, row.Hash, "Cache entry could not be deleted.", IsError: true));
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Report(new OperationLogEvent(DateTime.UtcNow, row.Hash, $"Delete failed: {ex.Message}", IsError: true));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ToggleProtectedAsync(NpxCacheItemViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        bool targetProtected = !row.IsProtected;

        try
        {
            var updated = await _settingsRepository.UpdateAsync(current =>
            {
                var nextProtected = new HashSet<string>(current.ProtectedNpxHashes, StringComparer.OrdinalIgnoreCase);
                if (targetProtected)
                {
                    nextProtected.Add(row.Hash);
                }
                else
                {
                    nextProtected.Remove(row.Hash);
                }

                return current with { ProtectedNpxHashes = nextProtected };
            }).ConfigureAwait(true);

            _settings = updated;
            row.IsProtected = targetProtected;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                row.Hash,
                $"Could not update protected status: {ex.Message}",
                IsError: true));
        }
    }

    private async Task LoadItemsAsync()
    {
        var items = await _cacheService.ScanCacheAsync().ConfigureAwait(true);

        Items.Clear();
        foreach (var item in items.OrderByDescending(i => i.TotalSizeBytes))
        {
            Items.Add(new NpxCacheItemViewModel(item)
            {
                IsProtected = _settings.ProtectedNpxHashes.Contains(item.Hash)
            });
        }

        RecalculateTotal();
    }

    private void RecalculateTotal() => TotalSizeBytes = Items.Sum(i => i.TotalSizeBytes);
}
