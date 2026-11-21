namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

public interface IUpdateDiscoveryService
{
    PackageSource Source { get; }
    Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default);
}
