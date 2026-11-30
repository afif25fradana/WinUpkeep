namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class FakeUpdateDiscoveryService : IUpdateDiscoveryService
{
    private readonly Func<bool, IReadOnlyList<PackageItem>> _handler;

    public FakeUpdateDiscoveryService(
        PackageSource source,
        Func<bool, IReadOnlyList<PackageItem>>? handler = null)
    {
        Source = source;
        _handler = handler ?? (_ => Array.Empty<PackageItem>());
    }

    public PackageSource Source { get; }

    public int CallCount { get; private set; }

    public bool? LastIncludeUnknown { get; private set; }

    public Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
    {
        CallCount++;
        LastIncludeUnknown = includeUnknown;
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_handler(includeUnknown));
    }
}
