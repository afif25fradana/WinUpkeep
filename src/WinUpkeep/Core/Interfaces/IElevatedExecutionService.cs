namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

public interface IElevatedExecutionService
{
    Task<IReadOnlyDictionary<string, UpgradeResult>> RunWinGetBatchElevatedAsync(
        IReadOnlyList<PackageItem> packages,
        IProgress<OperationLogEvent>? progress = null,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress = null,
        CancellationToken ct = default);
}
