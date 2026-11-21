namespace WinUpkeep.Core.Models;

public sealed record NpxCacheItem(
    string Hash,
    string DirectoryPath,
    IReadOnlyList<string> Packages,
    long TotalSizeBytes,
    DateTime LastAccessedUtc,
    bool IsEmptyOrInvalid,
    bool IsProtected,
    bool IsLockedByRunningProcess);
