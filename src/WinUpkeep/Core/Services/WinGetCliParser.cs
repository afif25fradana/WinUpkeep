namespace WinUpkeep.Core.Services;

using System.Text.RegularExpressions;
using WinUpkeep.Core.Models;

public static class WinGetCliParser
{
    private enum TableSection
    {
        None,
        Upgrades,
        ExplicitTargeting,
        Pinned
    }

    public static IReadOnlyList<PackageItem> ParseUpgradeOutput(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return Array.Empty<PackageItem>();
        }

        var lines = stdout.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        var packages = new List<PackageItem>();
        var currentSection = TableSection.Upgrades;

        int nameCol = -1;
        int idCol = -1;
        int versionCol = -1;
        int availableCol = -1;
        int sourceCol = -1;
        bool inTable = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.Contains("require explicit targeting", StringComparison.OrdinalIgnoreCase))
            {
                currentSection = TableSection.ExplicitTargeting;
                inTable = false;
                continue;
            }

            if (trimmed.Contains("pins preventing upgrade", StringComparison.OrdinalIgnoreCase))
            {
                currentSection = TableSection.Pinned;
                inTable = false;
                continue;
            }

            if (trimmed.Contains("No available upgrade found", StringComparison.OrdinalIgnoreCase))
            {
                inTable = false;
                continue;
            }

            if (Regex.IsMatch(trimmed, @"^\d+\s+(upgrades?|Aktualisierung(en)?)\s+(available|verfügbar)", RegexOptions.IgnoreCase))
            {
                inTable = false;
                currentSection = TableSection.Upgrades;
                continue;
            }

            // Check for separator line (e.g. "----------------------")
            if (trimmed.Length >= 3 && trimmed.All(c => c == '-' || char.IsWhiteSpace(c)) && trimmed.StartsWith("---"))
            {
                if (i > 0)
                {
                    var headerLine = lines[i - 1];
                    (nameCol, idCol, versionCol, availableCol, sourceCol) = ResolveHeaderOffsets(headerLine);
                    inTable = (nameCol >= 0 && idCol >= 0 && (availableCol >= 0 || sourceCol >= 0));
                }
                continue;
            }

            if (!inTable)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                inTable = false;
                currentSection = TableSection.Upgrades;
                continue;
            }

            if (currentSection == TableSection.Pinned)
            {
                continue;
            }

            var name = SafeSlice(line, nameCol, idCol);
            int idEnd = versionCol >= 0 ? versionCol : sourceCol;
            var id = SafeSlice(line, idCol, idEnd);
            int versionEnd = availableCol >= 0 ? availableCol : sourceCol;
            var version = versionCol >= 0 ? SafeSlice(line, versionCol, versionEnd) : string.Empty;
            var available = availableCol >= 0
                ? (sourceCol > 0 ? SafeSlice(line, availableCol, sourceCol) : SafeSlice(line, availableCol))
                : string.Empty;
            var source = sourceCol > 0 ? SafeSlice(line, sourceCol) : null;

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var cleanedInstalled = CleanVersion(version);
            var cleanedAvailable = CleanVersion(available);
            var requiresExplicitTarget = currentSection == TableSection.ExplicitTargeting;
            var status = requiresExplicitTarget ? PackageStatus.ManualUpgradeRequired : PackageStatus.UpdateAvailable;

            packages.Add(new PackageItem(
                Source: PackageSource.WinGet,
                Id: id,
                Name: name,
                InstalledVersion: cleanedInstalled,
                AvailableVersion: cleanedAvailable,
                WantedVersion: null,
                SourceName: string.IsNullOrWhiteSpace(source) ? null : source,
                RequiresExplicitTarget: requiresExplicitTarget,
                Status: status,
                ErrorMessage: null));
        }

        return packages;
    }

    private static (int Name, int Id, int Version, int Available, int Source) ResolveHeaderOffsets(string headerLine)
    {
        int name = headerLine.IndexOf("Name", StringComparison.OrdinalIgnoreCase);
        int id = headerLine.IndexOf("Id", StringComparison.OrdinalIgnoreCase);
        if (id < 0) id = headerLine.IndexOf("ID", StringComparison.Ordinal);
        int version = headerLine.IndexOf("Version", StringComparison.OrdinalIgnoreCase);
        int available = headerLine.IndexOf("Available", StringComparison.OrdinalIgnoreCase);
        int source = headerLine.IndexOf("Source", StringComparison.OrdinalIgnoreCase);

        if (name >= 0 && id > name)
        {
            if (version > id && available > version)
            {
                return (name, id, version, available, source);
            }

            if (available < 0 && version > id && source > version)
            {
                return (name, id, version, -1, source);
            }

            if (version < 0 && available < 0 && source > id)
            {
                return (name, id, -1, -1, source);
            }
        }

        // Fallback for non-English headers (German, French, etc.) based on whitespace token boundaries
        var matches = Regex.Matches(headerLine, @"\S+(?:\s\S+)*(?=\s{2,}|$)");
        if (matches.Count >= 4)
        {
            name = matches[0].Index;
            id = matches[1].Index;
            version = matches[2].Index;
            available = matches[3].Index;
            source = matches.Count >= 5 ? matches[4].Index : -1;
            return (name, id, version, available, source);
        }

        return (-1, -1, -1, -1, -1);
    }

    private static string SafeSlice(string line, int start, int end = -1)
    {
        if (start < 0 || start >= line.Length)
        {
            return string.Empty;
        }

        if (end < 0 || end >= line.Length)
        {
            return line[start..].Trim();
        }

        if (end <= start)
        {
            return string.Empty;
        }

        return line[start..end].Trim();
    }

    private static string CleanVersion(string version)
    {
        return version.TrimStart('<', ' ').Trim();
    }
}
