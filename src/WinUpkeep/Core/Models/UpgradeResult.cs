namespace WinUpkeep.Core.Models;

public sealed record UpgradeResult(
    PackageStatus Status,
    int ExitCode,
    string? ErrorMessage = null);
