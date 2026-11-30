namespace WinUpkeep.Core.Models;

using System.Text.Json.Serialization;

public sealed record AppSettings
{
    public int Version { get; init; } = 1;
    public HashSet<string> IgnoredPackages { get; init; }
    public HashSet<string> ProtectedNpxHashes { get; init; }
    public bool AutoCheckOnLaunch { get; init; } = true;
    public bool IncludeUnknownWinGet { get; init; } = false;

    [JsonConstructor]
    public AppSettings(
        int version = 1,
        HashSet<string>? ignoredPackages = null,
        HashSet<string>? protectedNpxHashes = null,
        bool autoCheckOnLaunch = true,
        bool includeUnknownWinGet = false)
    {
        Version = version;
        IgnoredPackages = ignoredPackages is not null
            ? new HashSet<string>(ignoredPackages, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ProtectedNpxHashes = protectedNpxHashes is not null
            ? new HashSet<string>(protectedNpxHashes, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AutoCheckOnLaunch = autoCheckOnLaunch;
        IncludeUnknownWinGet = includeUnknownWinGet;
    }

    private AppSettings(AppSettings original)
    {
        Version = original.Version;
        IgnoredPackages = new HashSet<string>(original.IgnoredPackages, StringComparer.OrdinalIgnoreCase);
        ProtectedNpxHashes = new HashSet<string>(original.ProtectedNpxHashes, StringComparer.OrdinalIgnoreCase);
        AutoCheckOnLaunch = original.AutoCheckOnLaunch;
        IncludeUnknownWinGet = original.IncludeUnknownWinGet;
    }

    public AppSettings DeepCopy(bool? includeUnknownWinGet = null, bool? autoCheckOnLaunch = null) => new(
        Version,
        IgnoredPackages,
        ProtectedNpxHashes,
        autoCheckOnLaunch ?? AutoCheckOnLaunch,
        includeUnknownWinGet ?? IncludeUnknownWinGet);
}
