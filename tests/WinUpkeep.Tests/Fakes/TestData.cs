namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Models;

internal static class TestData
{
    internal static PackageItem WinGet(
        string id,
        string? name = null,
        string installedVersion = "1.0.0",
        string availableVersion = "1.1.0",
        bool requiresExplicitTarget = false,
        PackageStatus status = PackageStatus.UpdateAvailable) =>
        new(
            Source: PackageSource.WinGet,
            Id: id,
            Name: name ?? id,
            InstalledVersion: installedVersion,
            AvailableVersion: availableVersion,
            SourceName: "winget",
            RequiresExplicitTarget: requiresExplicitTarget,
            Status: status);

    internal static PackageItem Npm(
        string id,
        string installedVersion = "1.0.0",
        string wantedVersion = "1.1.0",
        string latestVersion = "1.1.0") =>
        new(
            Source: PackageSource.NpmGlobal,
            Id: id,
            Name: id,
            InstalledVersion: installedVersion,
            AvailableVersion: latestVersion,
            WantedVersion: wantedVersion);

    internal static NpxCacheItem Npx(
        string hash,
        long totalSizeBytes = 0,
        bool isEmptyOrInvalid = false,
        params string[] packages) =>
        new(
            Hash: hash,
            DirectoryPath: @"C:\npm-cache\_npx\" + hash,
            Packages: packages,
            TotalSizeBytes: totalSizeBytes,
            LastAccessedUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            IsEmptyOrInvalid: isEmptyOrInvalid,
            IsProtected: false,
            IsLockedByRunningProcess: false);
}
