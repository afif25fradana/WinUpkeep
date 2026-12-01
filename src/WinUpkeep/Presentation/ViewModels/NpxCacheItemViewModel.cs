namespace WinUpkeep.Presentation.ViewModels;

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using WinUpkeep.Core.Models;

public sealed partial class NpxCacheItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdleCached))]
    private bool _isProtected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdleCached))]
    private bool _isLockedByRunningProcess;

    public NpxCacheItemViewModel(NpxCacheItem model)
    {
        ArgumentNullException.ThrowIfNull(model);

        Model = model;
        _isProtected = model.IsProtected;
        _isLockedByRunningProcess = model.IsLockedByRunningProcess;
    }

    public NpxCacheItem Model { get; }

    public string Hash => Model.Hash;
    public string DirectoryPath => Model.DirectoryPath;
    public IReadOnlyList<string> Packages => Model.Packages;
    public long TotalSizeBytes => Model.TotalSizeBytes;
    public DateTime LastAccessedUtc => Model.LastAccessedUtc;
    public bool IsEmptyOrInvalid => Model.IsEmptyOrInvalid;

    public bool IsIdleCached => !IsEmptyOrInvalid && !IsProtected && !IsLockedByRunningProcess;

    public string PackagesDisplay => Packages.Count == 0
        ? "(no packages)"
        : string.Join(", ", Packages);

    public string TotalSizeDisplay => FormatSize(TotalSizeBytes);

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1024L * 1024 => (bytes / 1024.0 / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        >= 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => bytes.ToString(CultureInfo.InvariantCulture) + " B"
    };
}
