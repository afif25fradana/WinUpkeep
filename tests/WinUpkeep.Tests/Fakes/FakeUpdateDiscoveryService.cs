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

    /// <summary>Optional hook to hold a discovery call open so re-entrancy can be exercised.</summary>
    public Func<bool, Task>? BeforeReturn { get; set; }

    public int CallCount { get; private set; }

    public bool? LastIncludeUnknown { get; private set; }

    public async Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
    {
        CallCount++;
        LastIncludeUnknown = includeUnknown;
        ct.ThrowIfCancellationRequested();

        if (BeforeReturn is not null)
        {
            await BeforeReturn(includeUnknown);
        }

        return _handler(includeUnknown);
    }
}
