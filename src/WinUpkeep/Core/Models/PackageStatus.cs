namespace WinUpkeep.Core.Models;

public enum PackageStatus
{
    UpdateAvailable = 0,
    UpToDate = 1,
    Installing = 2,
    Success = 3,
    Failed = 4,
    Skipped = 5,
    Cancelled = 6,
    ManualUpgradeRequired = 7,
    UserScopeRequired = 8
}
