namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class WinGetDiscoveryService : IUpdateDiscoveryService
{
    private readonly IProcessRunner _processRunner;

    public PackageSource Source => PackageSource.WinGet;

    public WinGetDiscoveryService(IProcessRunner processRunner)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public async Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var args = new List<string>
        {
            "upgrade",
            "--output-locale", "en-US",
            "--accept-source-agreements",
            "--disable-interactivity"
        };

        if (includeUnknown)
        {
            args.Add("--include-unknown");
        }

        ProcessResult processResult;
        try
        {
            processResult = await _processRunner.RunAsync(
                WinGetExecutionService.ResolveWinGetExe(),
                args,
                workingDirectory: Environment.SystemDirectory,
                timeout: TimeSpan.FromSeconds(60),
                ct: ct);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            throw new InvalidOperationException("WinGet (winget.exe) was not found or could not be launched.", ex);
        }

        if (processResult.TimedOut)
        {
            throw new TimeoutException("WinGet upgrade discovery timed out.");
        }

        if (processResult.ExitCode != 0 && processResult.ExitCode != 1)
        {
            var detail = !string.IsNullOrWhiteSpace(processResult.StandardError)
                ? processResult.StandardError.Trim()
                : processResult.StandardOutput?.Trim();
            if (!string.IsNullOrWhiteSpace(detail))
            {
                if (detail.Length > 500)
                {
                    detail = detail[..500] + "...";
                }

                throw new InvalidOperationException($"WinGet upgrade discovery failed with exit code {processResult.ExitCode}: {detail}");
            }

            throw new InvalidOperationException($"WinGet upgrade discovery failed with exit code {processResult.ExitCode}.");
        }

        if (string.IsNullOrWhiteSpace(processResult.StandardOutput))
        {
            return Array.Empty<PackageItem>();
        }

        var parsed = WinGetCliParser.ParseUpgradeOutput(processResult.StandardOutput);
        if (parsed.Count == 0)
        {
            return parsed;
        }

        var resolved = new List<PackageItem>(parsed.Count);

        foreach (var item in parsed)
        {
            ct.ThrowIfCancellationRequested();

            if (item.Id.EndsWith('…') || item.Id.EndsWith("..."))
            {
                var resolvedItem = await TryResolveTruncatedIdAsync(item, ct);
                resolved.Add(resolvedItem);
            }
            else
            {
                resolved.Add(item);
            }
        }

        return resolved;
    }

    private async Task<PackageItem> TryResolveTruncatedIdAsync(PackageItem item, CancellationToken ct)
    {
        const int WingetMultipleApplicationsFound = unchecked((int)0x8A150016); // -1978335210

        PackageItem ManualUpgrade(string error) => item with
        {
            Status = PackageStatus.ManualUpgradeRequired,
            ErrorMessage = error
        };

        var prefix = item.Id.TrimEnd('…', '.', ' ');
        if (!WinGetExecutionService.IsValidPackageId(prefix) ||
            (!string.IsNullOrEmpty(item.SourceName) && !WinGetExecutionService.IsValidSourceName(item.SourceName)))
        {
            return ManualUpgrade("Unable to resolve truncated WinGet ID");
        }

        var wingetExe = WinGetExecutionService.ResolveWinGetExe();

        async Task<ProcessResult?> RunWinGetQueryAsync(params string[] verbAndTarget)
        {
            var args = new List<string>(verbAndTarget);
            if (!string.IsNullOrEmpty(item.SourceName))
            {
                args.Add("--source");
                args.Add(item.SourceName);
            }

            args.AddRange(
            [
                "--accept-source-agreements",
                "--disable-interactivity",
                "--output-locale", "en-US"
            ]);

            try
            {
                return await _processRunner.RunAsync(
                    wingetExe,
                    args,
                    workingDirectory: Environment.SystemDirectory,
                    timeout: TimeSpan.FromSeconds(30),
                    ct: ct);
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
            {
                return null;
            }
        }

        var listResult = await RunWinGetQueryAsync("list", "--id", prefix);
        if (listResult is null)
        {
            return ManualUpgrade("WinGet binary not available");
        }

        var candidates = listResult.ExitCode == 0 && !string.IsNullOrWhiteSpace(listResult.StandardOutput)
            ? WinGetCliParser.ParseUpgradeOutput(listResult.StandardOutput)
            : Array.Empty<PackageItem>();

        var (matchedItem, isAmbiguous) = MatchCandidate(candidates, item, prefix);
        if (matchedItem is not null)
        {
            return matchedItem;
        }

        if (isAmbiguous)
        {
            return ManualUpgrade("Ambiguous truncated WinGet ID");
        }

        if (candidates.Count == 0)
        {
            var showResult = await RunWinGetQueryAsync("show", prefix);
            if (showResult is null)
            {
                return ManualUpgrade("WinGet binary not available");
            }

            if (showResult.ExitCode == 0 && !string.IsNullOrWhiteSpace(showResult.StandardOutput))
            {
                var foundMatch = Regex.Match(
                    showResult.StandardOutput,
                    @"(?:Found\s+.*\[|^\s*Id:\s*)(?<id>[^\]\r\n]+)\]?",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline);

                if (foundMatch.Success)
                {
                    var showId = foundMatch.Groups["id"].Value.Trim();
                    if (WinGetExecutionService.IsValidPackageId(showId) &&
                        showId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return item with { Id = showId };
                    }
                }
            }
            else if (showResult.ExitCode == WingetMultipleApplicationsFound && !string.IsNullOrWhiteSpace(showResult.StandardOutput))
            {
                var showCandidates = WinGetCliParser.ParseUpgradeOutput(showResult.StandardOutput);
                var (showMatched, showAmbiguous) = MatchCandidate(showCandidates, item, prefix);
                if (showMatched is not null)
                {
                    return showMatched;
                }

                if (showAmbiguous)
                {
                    return ManualUpgrade("Ambiguous truncated WinGet ID");
                }
            }
        }

        return ManualUpgrade("Unable to resolve truncated WinGet ID");
    }

    private static (PackageItem? Resolved, bool Ambiguous) MatchCandidate(
        IReadOnlyList<PackageItem> candidates,
        PackageItem item,
        string prefix)
    {
        var matching = candidates.Where(c =>
            WinGetExecutionService.IsValidPackageId(c.Id) &&
            c.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matching.Count == 1)
        {
            return (item with { Id = matching[0].Id }, false);
        }

        if (matching.Count > 1)
        {
            var exactMatch = matching.Where(c =>
                !string.IsNullOrEmpty(item.Name) && string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(item.InstalledVersion) && string.Equals(c.InstalledVersion, item.InstalledVersion, StringComparison.OrdinalIgnoreCase)).ToList();

            if (exactMatch.Count == 1)
            {
                return (item with { Id = exactMatch[0].Id }, false);
            }

            var nameMatch = matching.Where(c =>
                !string.IsNullOrEmpty(item.Name) && string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase)).ToList();

            if (nameMatch.Count == 1)
            {
                return (item with { Id = nameMatch[0].Id }, false);
            }

            var versionMatch = matching.Where(c =>
                !string.IsNullOrEmpty(item.InstalledVersion) && string.Equals(c.InstalledVersion, item.InstalledVersion, StringComparison.OrdinalIgnoreCase)).ToList();

            if (versionMatch.Count == 1)
            {
                return (item with { Id = versionMatch[0].Id }, false);
            }

            return (null, true);
        }

        return (null, false);
    }
}
