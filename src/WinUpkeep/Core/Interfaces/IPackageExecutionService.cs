namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

public interface IPackageExecutionService
{
    PackageSource Source { get; }

    Task<UpgradeResult> UpgradePackageAsync(
        PackageItem package,
        bool interactive = false,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default);
}
