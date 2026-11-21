namespace WinUpkeep.Core.Models;

public sealed record PackageItem(
    PackageSource Source,
    string Id,
    string Name,
    string InstalledVersion,
    string AvailableVersion,
    string? WantedVersion = null,
    string? SourceName = null,
    bool RequiresExplicitTarget = false,
    PackageStatus Status = PackageStatus.UpdateAvailable,
    string? ErrorMessage = null)
{
    public string CompositeKey => $"{Source}:{Id}";

    public bool IsMajorUpdate =>
        Source == PackageSource.NpmGlobal &&
        !string.IsNullOrWhiteSpace(WantedVersion) &&
        !string.Equals(WantedVersion, AvailableVersion, StringComparison.OrdinalIgnoreCase);
}
