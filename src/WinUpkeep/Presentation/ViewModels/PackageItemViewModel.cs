namespace WinUpkeep.Presentation.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using WinUpkeep.Core.Models;

public sealed partial class PackageItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isIgnored;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarningNotice), nameof(ShowManualBadge))]
    private PackageStatus _status;

    [ObservableProperty]
    private string? _errorMessage;

    public PackageItemViewModel(PackageItem model, bool isIgnored = false)
    {
        ArgumentNullException.ThrowIfNull(model);

        Model = model;
        _isIgnored = isIgnored;
        _status = model.Status;
        _errorMessage = model.ErrorMessage;
        _isSelected = !isIgnored && !model.RequiresExplicitTarget;
    }

    public PackageItem Model { get; }

    public PackageSource Source => Model.Source;
    public string Id => Model.Id;
    public string Name => Model.Name;
    public string InstalledVersion => Model.InstalledVersion;
    public string AvailableVersion => Model.AvailableVersion;
    public string? WantedVersion => Model.WantedVersion;
    public string? SourceName => Model.SourceName;
    public bool RequiresExplicitTarget => Model.RequiresExplicitTarget;
    public bool IsMajorUpdate => Model.IsMajorUpdate;
    public string CompositeKey => Model.CompositeKey;

    public bool ShowManualBadge =>
        RequiresExplicitTarget || Status == PackageStatus.ManualUpgradeRequired;

    public string? WarningNotice => ShowManualBadge
        ? "Self-updating app — forcing upgrade via WinGet may fail (0x8A150114); update in-app or Ignore."
        : null;

    partial void OnIsIgnoredChanged(bool value)
    {
        if (value)
        {
            IsSelected = false;
        }
    }

    partial void OnIsSelectedChanged(bool value)
    {
        // The grid keeps the checkbox live on dimmed rows; an ignored package must never re-enter a batch
        if (value && IsIgnored)
        {
            IsSelected = false;
        }
    }
}
