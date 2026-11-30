namespace WinUpkeep.Presentation.ViewModels;

using WinUpkeep.Core.Models;

internal static class SettingsSnapshot
{
    internal static AppSettings Copy(
        AppSettings source,
        bool? includeUnknownWinGet = null,
        bool? autoCheckOnLaunch = null) => new(
            source.Version,
            new HashSet<string>(source.IgnoredPackages, StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(source.ProtectedNpxHashes, StringComparer.OrdinalIgnoreCase),
            autoCheckOnLaunch ?? source.AutoCheckOnLaunch,
            includeUnknownWinGet ?? source.IncludeUnknownWinGet);
}
