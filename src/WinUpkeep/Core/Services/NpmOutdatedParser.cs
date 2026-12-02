namespace WinUpkeep.Core.Services;

using System.Text.Json;
using System.Text.RegularExpressions;
using WinUpkeep.Core.Models;

public static class NpmOutdatedParser
{
    private static readonly Regex PackageNameRegex = new(
        @"^(@[a-z0-9][a-z0-9_.-]*/)?[a-z0-9][a-z0-9_.-]*\z",
        RegexOptions.Compiled);

    private static readonly Regex VersionRegex = new(
        @"^(latest|[0-9]+\.[0-9]+\.[0-9]+([\-+][0-9A-Za-z.-]+)?)\z",
        RegexOptions.Compiled);

    public static bool IsValidPackageName(string packageName) =>
        !string.IsNullOrWhiteSpace(packageName) && PackageNameRegex.IsMatch(packageName);

    public static bool IsValidVersion(string version) =>
        !string.IsNullOrWhiteSpace(version) && VersionRegex.IsMatch(version);

    public static IReadOnlyList<PackageItem> ParseOutdatedJson(string stdout, int exitCode = 0, string? stderr = null)
    {
        if (exitCode != 0 && exitCode != 1)
        {
            var detail = stderr?.Trim();
            if (!string.IsNullOrEmpty(detail))
            {
                if (detail.Length > 500)
                {
                    detail = detail[..500] + "...";
                }

                throw new InvalidOperationException($"npm outdated failed with exit code {exitCode}: {detail}");
            }

            throw new InvalidOperationException($"npm outdated failed with exit code {exitCode}.");
        }

        if (string.IsNullOrWhiteSpace(stdout))
        {
            return Array.Empty<PackageItem>();
        }

        using var doc = JsonDocument.Parse(stdout);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<PackageItem>();
        }

        var packages = new List<PackageItem>();

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var packageName = prop.Name;
            if (!PackageNameRegex.IsMatch(packageName))
            {
                continue;
            }

            if (prop.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var element = prop.Value;

            string? current = element.TryGetProperty("current", out var curProp) && curProp.ValueKind == JsonValueKind.String
                ? curProp.GetString()
                : null;

            string? wanted = element.TryGetProperty("wanted", out var wantProp) && wantProp.ValueKind == JsonValueKind.String
                ? wantProp.GetString()
                : null;

            string? latest = element.TryGetProperty("latest", out var latProp) && latProp.ValueKind == JsonValueKind.String
                ? latProp.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(latest) || !VersionRegex.IsMatch(latest))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(wanted) && !VersionRegex.IsMatch(wanted))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(current) && current != "Unknown" && !VersionRegex.IsMatch(current))
            {
                continue;
            }

            var installedVersion = string.IsNullOrWhiteSpace(current) ? "Unknown" : current;
            var wantedVersion = string.IsNullOrWhiteSpace(wanted) ? latest : wanted;

            packages.Add(new PackageItem(
                Source: PackageSource.NpmGlobal,
                Id: packageName,
                Name: packageName,
                InstalledVersion: installedVersion,
                AvailableVersion: latest,
                WantedVersion: wantedVersion,
                SourceName: null,
                RequiresExplicitTarget: false,
                Status: PackageStatus.UpdateAvailable,
                ErrorMessage: null));
        }

        return packages;
    }
}
