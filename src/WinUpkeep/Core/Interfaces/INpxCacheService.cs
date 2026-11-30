namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

public enum NpxDeleteStatus
{
    Deleted,
    LockedInUse,
    NotFound,
    Failed
}

public sealed record NpxPruneResult(
    int DeletedCount,
    IReadOnlyList<string> LockedHashes);

public interface INpxCacheService
{
    Task<IReadOnlyList<NpxCacheItem>> ScanCacheAsync(CancellationToken ct = default);

    Task<NpxPruneResult> PruneOrphanedAsync(
        IReadOnlySet<string>? protectedHashes = null,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default);

    Task<NpxDeleteStatus> DeleteItemAsync(
        string hash,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default);
}
