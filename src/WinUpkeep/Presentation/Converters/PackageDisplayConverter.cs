namespace WinUpkeep.Presentation.Converters;

using System.Globalization;
using System.Windows.Data;
using WinUpkeep.Core.Models;

public sealed class PackageDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            PackageStatus.UpdateAvailable => "Update Available",
            PackageStatus.UpToDate => "Up to Date",
            PackageStatus.Installing => "Installing...",
            PackageStatus.Success => "Updated",
            PackageStatus.Failed => "Failed",
            PackageStatus.Skipped => "Skipped",
            PackageStatus.Cancelled => "Cancelled",
            PackageStatus.ManualUpgradeRequired => "Manual Required",
            PackageStatus.UserScopeRequired => "User Scope",
            PackageSource.WinGet => "WinGet",
            PackageSource.NpmGlobal => "npm",
            null => string.Empty,
            _ => value.ToString() ?? string.Empty
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
