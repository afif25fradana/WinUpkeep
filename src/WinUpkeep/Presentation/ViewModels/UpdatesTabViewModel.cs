namespace WinUpkeep.Presentation.ViewModels;

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Security.Principal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed partial class UpdatesTabViewModel : ObservableObject
{
    private readonly IReadOnlyList<IUpdateDiscoveryService> _discoveryServices;
    private readonly IReadOnlyList<IPackageExecutionService> _executionServices;
    private readonly IElevatedExecutionService _elevatedExecution;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IProgress<OperationLogEvent> _log;
    private readonly Func<bool> _isProcessElevated;

    private readonly HashSet<PackageItemViewModel> _subscribedRows = new();
    private AppSettings _settings = new();
    private CancellationTokenSource? _batchCts;
    private bool _isInitializing;
    private bool _suppressIncludeUnknownChanged;

    public UpdatesTabViewModel(
        IReadOnlyList<IUpdateDiscoveryService> discoveryServices,
        IReadOnlyList<IPackageExecutionService> executionServices,
        IElevatedExecutionService elevatedExecution,
        ISettingsRepository settingsRepository,
        IProgress<OperationLogEvent> log,
        Func<bool>? isProcessElevated = null)
    {
        _discoveryServices = discoveryServices ?? throw new ArgumentNullException(nameof(discoveryServices));
        _executionServices = executionServices ?? throw new ArgumentNullException(nameof(executionServices));
        _elevatedExecution = elevatedExecution ?? throw new ArgumentNullException(nameof(elevatedExecution));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _isProcessElevated = isProcessElevated ?? IsCurrentProcessElevated;

        Packages.CollectionChanged += Packages_CollectionChanged;
    }

    public ObservableCollection<PackageItemViewModel> Packages { get; } = new();

    public ObservableCollection<PackageItemViewModel> VisiblePackages { get; } = new();

    /// <summary>Setter-driven refresh is started from a property setter, so tests await this instead of racing it.</summary>
    internal Task? PendingRefresh { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyStateMessage), nameof(CanToggleSelectAll))]
    [NotifyCanExecuteChangedFor(
        nameof(CheckUpdatesCommand),
        nameof(UpdateSelectedCommand),
        nameof(UpdateAllElevatedCommand),
        nameof(RetryInteractiveCommand),
        nameof(IgnoreCommand),
        nameof(UnignoreCommand),
        nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyStateMessage))]
    private bool _hasScanned;

    [ObservableProperty]
    private bool _showIgnored;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private bool _includeUnknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyStateMessage))]
    private string? _discoveryWarning;

    public string EmptyStateMessage
    {
        get
        {
            if (IsBusy)
            {
                return "Checking for updates...";
            }

            if (!HasScanned)
            {
                return "Click Check Updates to scan for available updates.";
            }

            if (Packages.Count == 0 && !string.IsNullOrWhiteSpace(DiscoveryWarning))
            {
                return "Update discovery encountered errors. See the warning above or open the log.";
            }

            if (Packages.Count > 0 && VisiblePackages.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(FilterText))
                {
                    return "No packages match the current filter.";
                }

                if (!ShowIgnored)
                {
                    return "All discovered updates are ignored. Toggle Show Ignored to view them.";
                }

                return "No matching updates found.";
            }

            return "Everything is up to date";
        }
    }

    public bool HasSelection => Packages.Any(p => p.IsSelected);

    public bool CanToggleSelectAll => !IsBusy && VisiblePackages.Any(IsEligibleForSelectAll);

    public bool? SelectAllState
    {
        get
        {
            int eligible = 0;
            int selected = 0;
            foreach (var row in VisiblePackages)
            {
                if (!IsEligibleForSelectAll(row))
                {
                    continue;
                }

                eligible++;
                if (row.IsSelected)
                {
                    selected++;
                }
            }

            if (eligible == 0 || selected == 0)
            {
                return false;
            }

            return selected == eligible ? true : null;
        }
        set
        {
            if (!CanToggleSelectAll)
            {
                OnPropertyChanged(nameof(SelectAllState));
                return;
            }

            bool shouldSelect = SelectAllState != true;
            SetVisibleSelection(shouldSelect);
        }
    }

    public string SelectionSummary
    {
        get
        {
            int selectableCount = Packages.Count(p => !p.IsIgnored);
            if (selectableCount == 0)
            {
                return string.Empty;
            }

            int selectedCount = Packages.Count(p => p.IsSelected && !p.IsIgnored);
            return string.IsNullOrWhiteSpace(FilterText)
                ? $"{selectedCount} of {selectableCount} selected"
                : $"{selectedCount} of {selectableCount} selected ({VisiblePackages.Count} shown)";
        }
    }

    private bool CanStartBatch => !IsBusy;

    private bool CanUpdateSelection => !IsBusy && HasSelection;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _isInitializing = true;
        try
        {
            _settings = await _settingsRepository.LoadSettingsAsync(ct).ConfigureAwait(true);
            IncludeUnknown = _settings.IncludeUnknownWinGet;
        }
        finally
        {
            _isInitializing = false;
        }

        if (_settings.AutoCheckOnLaunch)
        {
            await CheckUpdatesCoreAsync(ct).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartBatch))]
    private Task CheckUpdatesAsync() => CheckUpdatesCoreAsync(CancellationToken.None);

    private async Task CheckUpdatesCoreAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            // InitializeAsync calls this directly, so guard re-entry from a user click during startup
            return;
        }

        CancellationTokenSource? linkedCts = null;
        IsBusy = true;

        try
        {
            DiscoveryWarning = null;
            ct.ThrowIfCancellationRequested();
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _batchCts = linkedCts;
            CancellationToken effectiveCt = linkedCts.Token;

            var previousSelection = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Packages)
            {
                previousSelection[p.CompositeKey] = previousSelection.TryGetValue(p.CompositeKey, out bool sel)
                    ? sel && p.IsSelected
                    : p.IsSelected;
            }

            var discovered = new List<PackageItem>();
            var failedSources = new List<string>();

            foreach (var service in _discoveryServices)
            {
                try
                {
                    var items = await service.DiscoverUpdatesAsync(IncludeUnknown, effectiveCt).ConfigureAwait(true);
                    discovered.AddRange(items);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failedSources.Add(service.Source.ToString());
                    _log.Report(new OperationLogEvent(
                        DateTime.UtcNow,
                        service.Source.ToString(),
                        $"Discovery failed: {ex.Message}",
                        IsError: true));
                }
            }

            Packages.Clear();
            foreach (var item in discovered
                .OrderBy(p => p.Source)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var row = new PackageItemViewModel(item, _settings.IgnoredPackages.Contains(item.CompositeKey));

                // Keep the user's manual selection changes across a refresh so a re-check
                // cannot silently re-arm or drop a package in the next batch
                if (previousSelection.TryGetValue(row.CompositeKey, out bool wasSelected))
                {
                    row.IsSelected = wasSelected && !row.IsIgnored;
                }

                Packages.Add(row);
            }

            DiscoveryWarning = failedSources.Count == 0
                ? null
                : $"Some ecosystems could not be checked ({string.Join(", ", failedSources)}). See the log.";

            HasScanned = true;
            ApplyFilter();
            string scanSummary = failedSources.Count == 0
                ? $"Update scan complete: {Packages.Count} {(Packages.Count == 1 ? "update" : "updates")} available."
                : $"Update scan finished with errors: {Packages.Count} {(Packages.Count == 1 ? "update" : "updates")} available; failed sources: {string.Join(", ", failedSources)}.";
            _log.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, scanSummary, IsError: failedSources.Count > 0));
        }
        catch (OperationCanceledException)
        {
            _log.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, "Operation cancelled by user.", IsError: true));
        }
        finally
        {
            _batchCts = null;
            linkedCts?.Dispose();
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUpdateSelection))]
    private async Task UpdateSelectedAsync()
    {
        var selected = Packages.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        await RunBatchAsync(ct => RunInProcessAsync(selected, interactive: false, ct)).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanUpdateSelection))]
    private async Task UpdateAllElevatedAsync()
    {
        var selected = Packages.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var winGetRows = selected.Where(r => r.Source == PackageSource.WinGet).ToList();
        var npmRows = selected.Where(r => r.Source != PackageSource.WinGet).ToList();

        await RunBatchAsync(async ct =>
        {
            if (winGetRows.Count > 0)
            {
                var rowsById = new Dictionary<string, List<PackageItemViewModel>>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in winGetRows)
                {
                    row.Status = PackageStatus.Installing;
                    if (!rowsById.TryGetValue(row.Id, out var matchingRows))
                    {
                        matchingRows = [];
                        rowsById[row.Id] = matchingRows;
                    }

                    matchingRows.Add(row);
                }

                var statusSync = new object();
                bool batchCompleted = false;

                void ApplyStatus((string PackageId, PackageStatus Status, string? Error) update)
                {
                    lock (statusSync)
                    {
                        if (batchCompleted || !rowsById.TryGetValue(update.PackageId, out var matchingRows))
                        {
                            return;
                        }

                        foreach (var row in matchingRows)
                        {
                            row.Status = update.Status;
                            row.ErrorMessage = update.Error;
                        }
                    }
                }

                IProgress<(string PackageId, PackageStatus Status, string? Error)> statusProgress =
                    SynchronizationContext.Current is not null
                        ? new Progress<(string PackageId, PackageStatus Status, string? Error)>(ApplyStatus)
                        : new ActionProgress<(string PackageId, PackageStatus Status, string? Error)>(ApplyStatus);

                IReadOnlyDictionary<string, UpgradeResult> results;
                try
                {
                    results = await _elevatedExecution
                        .RunWinGetBatchElevatedAsync(winGetRows.Select(r => r.Model).ToList(), _log, statusProgress, ct)
                        .ConfigureAwait(true);
                }
                finally
                {
                    lock (statusSync)
                    {
                        batchCompleted = true;
                    }
                }

                foreach (var row in winGetRows)
                {
                    if (results.TryGetValue(row.Id, out var result))
                    {
                        ApplyResult(row, result);
                    }
                    else
                    {
                        row.Status = PackageStatus.Failed;
                        row.ErrorMessage = "Elevated worker returned no result for this package.";
                    }
                }
            }

            bool elevatedCancelled = winGetRows.Count > 0 &&
                                     (ct.IsCancellationRequested || winGetRows.Any(r => r.Status == PackageStatus.Cancelled));

            if (!elevatedCancelled)
            {
                var userScopeRows = winGetRows.Where(r => r.Status == PackageStatus.UserScopeRequired).ToList();
                if (userScopeRows.Count > 0)
                {
                    if (_isProcessElevated())
                    {
                        _log.Report(new OperationLogEvent(
                            DateTime.UtcNow,
                            string.Empty,
                            $"Skipped non-elevated retry for {userScopeRows.Count} user-scope package(s) because WinUpkeep is running as Administrator (0x8A15007D). Relaunch WinUpkeep as a standard user to update them.",
                            IsError: false));
                        foreach (var row in userScopeRows)
                        {
                            row.ErrorMessage = "Relaunch as standard user (0x8A15007D).";
                        }
                    }
                    else
                    {
                        _log.Report(new OperationLogEvent(
                            DateTime.UtcNow,
                            string.Empty,
                            $"Retrying {userScopeRows.Count} user-scope WinGet package(s) without elevation...",
                            IsError: false));
                        try
                        {
                            await RunInProcessAsync(userScopeRows, interactive: false, ct).ConfigureAwait(true);
                            ct.ThrowIfCancellationRequested();
                        }
                        catch (OperationCanceledException)
                        {
                            foreach (var row in userScopeRows)
                            {
                                if (row.Status is PackageStatus.UserScopeRequired or PackageStatus.Installing)
                                {
                                    ApplyResult(row, new UpgradeResult(PackageStatus.Cancelled, -1, "Operation cancelled by user."));
                                }
                            }

                            throw;
                        }
                    }
                }
            }

            // npm self-update last: a self-update would lock binaries the other installs need
            if (npmRows.Count > 0)
            {
                if (elevatedCancelled)
                {
                    _log.Report(new OperationLogEvent(
                        DateTime.UtcNow,
                        string.Empty,
                        "The elevated batch did not run, so the npm packages were skipped as well. Check Updates and retry.",
                        IsError: true));
                    return;
                }

                await RunInProcessAsync(npmRows, interactive: false, ct).ConfigureAwait(true);
            }
        }).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanStartBatch))]
    private async Task RetryInteractiveAsync(PackageItemViewModel? row)
    {
        if (row is null || IsBusy)
        {
            return;
        }

        var service = FindExecutionService(row.Source);
        if (service is null)
        {
            Fail(row, $"No execution service for {row.Source}.");
            return;
        }

        await RunBatchAsync(async ct =>
        {
            row.Status = PackageStatus.Installing;
            var result = await service.UpgradePackageAsync(row.Model, interactive: true, _log, ct).ConfigureAwait(true);
            ApplyResult(row, result);
        }).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => CancelActiveOperation();

    internal void CancelActiveOperation()
    {
        var cts = Volatile.Read(ref _batchCts);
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
            // Batch finished between the null check and the cancel
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartBatch))]
    private Task IgnoreAsync(PackageItemViewModel? row) => SetIgnoredAsync(row, ignored: true);

    [RelayCommand(CanExecute = nameof(CanStartBatch))]
    private Task UnignoreAsync(PackageItemViewModel? row) => SetIgnoredAsync(row, ignored: false);

    partial void OnShowIgnoredChanged(bool value) => ApplyFilter();

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnIncludeUnknownChanged(bool value)
    {
        if (_isInitializing || _suppressIncludeUnknownChanged)
        {
            return;
        }

        PendingRefresh = ApplyIncludeUnknownAsync(value);
    }

    private async Task ApplyIncludeUnknownAsync(bool includeUnknown)
    {
        try
        {
            var updated = await _settingsRepository.UpdateAsync(
                current => current with { IncludeUnknownWinGet = includeUnknown }).ConfigureAwait(true);

            _settings = updated;

            if (IsBusy)
            {
                _log.Report(new OperationLogEvent(
                    DateTime.UtcNow,
                    string.Empty,
                    "Include Unknown changed; it applies on the next Check Updates."));
                return;
            }

            await CheckUpdatesAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            RevertIncludeUnknown();
            throw;
        }
        catch (Exception ex)
        {
            RevertIncludeUnknown();
            _log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                string.Empty,
                $"Could not apply the Include Unknown setting: {ex.Message}",
                IsError: true));
        }
    }

    private void RevertIncludeUnknown()
    {
        _suppressIncludeUnknownChanged = true;
        try
        {
            IncludeUnknown = _settings.IncludeUnknownWinGet;
        }
        finally
        {
            _suppressIncludeUnknownChanged = false;
        }
    }

    private async Task SetIgnoredAsync(PackageItemViewModel? row, bool ignored)
    {
        if (row is null)
        {
            return;
        }

        try
        {
            var updated = await _settingsRepository.UpdateAsync(current =>
            {
                var nextIgnored = new HashSet<string>(current.IgnoredPackages, StringComparer.OrdinalIgnoreCase);
                if (ignored)
                {
                    nextIgnored.Add(row.CompositeKey);
                }
                else
                {
                    nextIgnored.Remove(row.CompositeKey);
                }

                return current with { IgnoredPackages = nextIgnored };
            }).ConfigureAwait(true);

            _settings = updated;
            row.IsIgnored = ignored;
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Report(new OperationLogEvent(
                DateTime.UtcNow,
                row.Id,
                $"Could not update ignored status: {ex.Message}",
                IsError: true));
        }
    }

    private async Task RunBatchAsync(Func<CancellationToken, Task> body)
    {
        CancellationTokenSource? batchCts = null;
        IsBusy = true;

        try
        {
            batchCts = new CancellationTokenSource();
            _batchCts = batchCts;
            await body(batchCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            SettleInstallingRows(PackageStatus.Cancelled, "Operation cancelled by user.");
            _log.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, "Operation cancelled by user.", IsError: true));
        }
        catch (Exception ex)
        {
            SettleInstallingRows(PackageStatus.Failed, ex.Message);
            _log.Report(new OperationLogEvent(DateTime.UtcNow, string.Empty, $"Batch aborted: {ex.Message}", IsError: true));
        }
        finally
        {
            _batchCts = null;
            batchCts?.Dispose();
            IsBusy = false;
        }
    }

    private async Task RunInProcessAsync(
        IReadOnlyList<PackageItemViewModel> rows,
        bool interactive,
        CancellationToken ct)
    {
        foreach (var row in rows.OrderBy(r => IsNpmSelfUpdate(r) ? 1 : 0))
        {
            ct.ThrowIfCancellationRequested();

            var service = FindExecutionService(row.Source);
            if (service is null)
            {
                Fail(row, $"No execution service for {row.Source}.");
                continue;
            }

            row.Status = PackageStatus.Installing;
            var result = await service.UpgradePackageAsync(row.Model, interactive, _log, ct).ConfigureAwait(true);
            ApplyResult(row, result);
        }
    }

    private IPackageExecutionService? FindExecutionService(PackageSource source) =>
        _executionServices.FirstOrDefault(s => s.Source == source);

    private static bool IsNpmSelfUpdate(PackageItemViewModel row) =>
        row.Source == PackageSource.NpmGlobal && string.Equals(row.Id, "npm", StringComparison.OrdinalIgnoreCase);

    private static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void ApplyFilter()
    {
        string filter = FilterText.Trim();

        VisiblePackages.Clear();
        foreach (var row in Packages)
        {
            if (!ShowIgnored && row.IsIgnored)
            {
                continue;
            }

            if (filter.Length > 0 &&
                row.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                row.Id.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            VisiblePackages.Add(row);
        }

        OnPropertyChanged(nameof(EmptyStateMessage));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(SelectAllState));
        OnPropertyChanged(nameof(CanToggleSelectAll));
    }

    private void SettleInstallingRows(PackageStatus status, string? message)
    {
        foreach (var row in Packages.Where(r => r.Status == PackageStatus.Installing))
        {
            row.Status = status;
            row.ErrorMessage = message;
        }
    }

    private void ApplyResult(PackageItemViewModel row, UpgradeResult result)
    {
        row.Status = result.Status;
        row.ErrorMessage = result.ErrorMessage;
    }

    private void Fail(PackageItemViewModel row, string message)
    {
        row.Status = PackageStatus.Failed;
        row.ErrorMessage = message;
        _log.Report(new OperationLogEvent(DateTime.UtcNow, row.Id, message, IsError: true));
    }

    private void Packages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var oldRow in _subscribedRows)
            {
                oldRow.PropertyChanged -= Row_PropertyChanged;
            }
            _subscribedRows.Clear();

            foreach (var row in Packages)
            {
                if (_subscribedRows.Add(row))
                {
                    row.PropertyChanged += Row_PropertyChanged;
                }
            }
        }
        else
        {
            if (e.OldItems is not null)
            {
                foreach (PackageItemViewModel oldRow in e.OldItems)
                {
                    if (_subscribedRows.Remove(oldRow))
                    {
                        oldRow.PropertyChanged -= Row_PropertyChanged;
                    }
                }
            }

            if (e.NewItems is not null)
            {
                foreach (PackageItemViewModel newRow in e.NewItems)
                {
                    if (_subscribedRows.Add(newRow))
                    {
                        newRow.PropertyChanged += Row_PropertyChanged;
                    }
                }
            }
        }

        RefreshHasSelection();
        OnPropertyChanged(nameof(EmptyStateMessage));
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) ||
            string.Equals(e.PropertyName, nameof(PackageItemViewModel.IsSelected), StringComparison.Ordinal))
        {
            RefreshHasSelection();
        }
        else if (string.Equals(e.PropertyName, nameof(PackageItemViewModel.IsIgnored), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(SelectionSummary));
            OnPropertyChanged(nameof(SelectAllState));
            OnPropertyChanged(nameof(CanToggleSelectAll));
        }
    }

    private void RefreshHasSelection()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(SelectAllState));
        OnPropertyChanged(nameof(CanToggleSelectAll));
        UpdateSelectedCommand.NotifyCanExecuteChanged();
        UpdateAllElevatedCommand.NotifyCanExecuteChanged();
    }

    private static bool IsEligibleForSelectAll(PackageItemViewModel row) =>
        !row.IsIgnored && !row.RequiresExplicitTarget;

    private void SetVisibleSelection(bool isSelected)
    {
        foreach (var row in VisiblePackages)
        {
            if (IsEligibleForSelectAll(row))
            {
                row.IsSelected = isSelected;
            }
        }
    }

    private sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
