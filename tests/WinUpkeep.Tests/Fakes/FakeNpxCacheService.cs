namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class FakeNpxCacheService : INpxCacheService
{
    public List<NpxCacheItem> ScanResults { get; } = new();

    public Dictionary<string, NpxDeleteStatus> DeleteStatuses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public NpxPruneResult PruneResult { get; set; } = new(0, Array.Empty<string>());

    public IReadOnlySet<string>? LastProtectedHashes { get; private set; }

    public List<string> DeletedHashes { get; } = new();

    public int ScanCount { get; private set; }

    public Task<IReadOnlyList<NpxCacheItem>> ScanCacheAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ScanCount++;
        return Task.FromResult((IReadOnlyList<NpxCacheItem>)ScanResults.ToList());
    }

    public Task<NpxPruneResult> PruneOrphanedAsync(
        IReadOnlySet<string>? protectedHashes = null,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        LastProtectedHashes = protectedHashes;
        return Task.FromResult(PruneResult);
    }

    public Task<NpxDeleteStatus> DeleteItemAsync(
        string hash,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DeletedHashes.Add(hash);
        return Task.FromResult(DeleteStatuses.TryGetValue(hash, out var status) ? status : NpxDeleteStatus.Deleted);
    }
}
