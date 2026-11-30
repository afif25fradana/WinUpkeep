using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("WinUpkeep.Tests")]

namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class NpxCacheService : INpxCacheService
{
    private readonly IProcessRunner? _processRunner;
    private readonly string? _cacheRootOverride;
    private string? _resolvedRoot;

    public NpxCacheService(
        IProcessRunner? processRunner = null,
        string? cacheRootOverride = null)
    {
        _processRunner = processRunner;
        _cacheRootOverride = cacheRootOverride;
    }

    internal async Task<string> GetResolvedRootAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_cacheRootOverride))
        {
            return _cacheRootOverride;
        }

        if (_resolvedRoot != null)
        {
            return _resolvedRoot;
        }

        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "npm-cache",
            "_npx");

        var binaries = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new[] { "npm", "npm.cmd" }
            : new[] { "npm" };

        var runner = _processRunner ?? new ProcessRunner();

        foreach (var binary in binaries)
        {
            try
            {
                var result = await runner.RunAsync(
                    binary,
                    new[] { "config", "get", "cache" },
                    timeout: TimeSpan.FromSeconds(15),
                    ct: ct).ConfigureAwait(false);

                if (result.ExitCode == 0 && !result.TimedOut && !string.IsNullOrWhiteSpace(result.StandardOutput))
                {
                    var trimmed = result.StandardOutput.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(trimmed) && Directory.Exists(trimmed))
                    {
                        _resolvedRoot = Path.Combine(trimmed, "_npx");
                        return _resolvedRoot;
                    }
                }

                continue;
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
            {
                // Binary not found at this name; try next fallback candidate
            }
        }

        _resolvedRoot = fallback;
        return _resolvedRoot;
    }

    public async Task<IReadOnlyList<NpxCacheItem>> ScanCacheAsync(CancellationToken ct = default)
    {
        string rootPath = await GetResolvedRootAsync(ct).ConfigureAwait(false);

        return await Task.Run(() =>
        {
            var rootInfo = new DirectoryInfo(rootPath);
            if (!rootInfo.Exists)
            {
                return (IReadOnlyList<NpxCacheItem>)Array.Empty<NpxCacheItem>();
            }

            var items = new List<NpxCacheItem>();

            foreach (var dir in rootInfo.EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();

                // Skip ReparsePoint directory junctions and symlinks
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                // Crash recovery: directories left over from interrupted deletions
                if (dir.Name.EndsWith(".deleting", StringComparison.OrdinalIgnoreCase))
                {
                    long interruptedSize = ComputeDirectorySizeSafe(dir);
                    items.Add(new NpxCacheItem(
                        Hash: dir.Name,
                        DirectoryPath: dir.FullName,
                        Packages: new[] { "(Interrupted Deletion)" },
                        TotalSizeBytes: interruptedSize,
                        LastAccessedUtc: dir.LastWriteTimeUtc,
                        IsEmptyOrInvalid: true,
                        IsProtected: false,
                        IsLockedByRunningProcess: false));
                    continue;
                }

                var packageJsonPath = Path.Combine(dir.FullName, "package.json");
                var packages = new List<string>();
                bool isInvalidOrEmpty = false;

                if (!File.Exists(packageJsonPath))
                {
                    isInvalidOrEmpty = true;
                }
                else
                {
                    try
                    {
                        using var stream = File.OpenRead(packageJsonPath);
                        using var doc = JsonDocument.Parse(stream);
                        var root = doc.RootElement;

                        // 1. Try _npx.packages array first
                        if (root.TryGetProperty("_npx", out var npxProp) &&
                            npxProp.TryGetProperty("packages", out var pkgsProp) &&
                            pkgsProp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var elem in pkgsProp.EnumerateArray())
                            {
                                var str = elem.GetString();
                                if (!string.IsNullOrWhiteSpace(str))
                                {
                                    packages.Add(str);
                                }
                            }
                        }

                        // 2. Fall back to keys of "dependencies" dictionary
                        if (packages.Count == 0 &&
                            root.TryGetProperty("dependencies", out var depsProp) &&
                            depsProp.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in depsProp.EnumerateObject())
                            {
                                if (!string.IsNullOrWhiteSpace(prop.Name))
                                {
                                    packages.Add(prop.Name);
                                }
                            }
                        }

                        if (packages.Count == 0)
                        {
                            isInvalidOrEmpty = true;
                        }
                    }
                    catch (JsonException)
                    {
                        // Unparseable metadata is a genuine orphan candidate
                        isInvalidOrEmpty = true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Mid-write or locked: inconclusive, never treat as prunable
                        continue;
                    }
                }

                long totalSize = ComputeDirectorySizeSafe(dir);

                items.Add(new NpxCacheItem(
                    Hash: dir.Name,
                    DirectoryPath: dir.FullName,
                    Packages: packages,
                    TotalSizeBytes: totalSize,
                    LastAccessedUtc: dir.LastWriteTimeUtc,
                    IsEmptyOrInvalid: isInvalidOrEmpty,
                    IsProtected: false,
                    IsLockedByRunningProcess: false));
            }

            return (IReadOnlyList<NpxCacheItem>)items;
        }, ct).ConfigureAwait(false);
    }

    public async Task<NpxDeleteStatus> DeleteItemAsync(
        string hash,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return NpxDeleteStatus.Failed;
        }

        // Syntactic check: single-segment validation
        if (hash.Contains('/') ||
            hash.Contains('\\') ||
            hash.Contains("..") ||
            Path.IsPathRooted(hash) ||
            hash.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Path traversal or invalid characters detected.", IsError: true));
            return NpxDeleteStatus.Failed;
        }

        string rootPath = await GetResolvedRootAsync(ct).ConfigureAwait(false);
        string canonicalRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetPath = Path.Combine(canonicalRoot, hash);
        string canonicalTarget = Path.GetFullPath(targetPath);

        // Canonical containment check
        if (!canonicalTarget.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            canonicalTarget.Equals(canonicalRoot, StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Path containment check violated.", IsError: true));
            return NpxDeleteStatus.Failed;
        }

        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();

            var targetInfo = new DirectoryInfo(canonicalTarget);
            if (!targetInfo.Exists)
            {
                return NpxDeleteStatus.NotFound;
            }

            FileAttributes targetAttributes;
            try
            {
                targetAttributes = targetInfo.Attributes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, $"Cannot read directory attributes: {ex.Message}", IsError: true));
                return NpxDeleteStatus.Failed;
            }

            // Defense in depth: scan skips reparse points, so never delete through a junction or symlink
            if ((targetAttributes & FileAttributes.ReparsePoint) != 0)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Refusing to delete a reparse point (junction or symlink).", IsError: true));
                return NpxDeleteStatus.Failed;
            }

            bool isAlreadyDeleting = canonicalTarget.EndsWith(".deleting", StringComparison.OrdinalIgnoreCase);
            string pathToPrune = canonicalTarget;

            if (!isAlreadyDeleting)
            {
                string tempDeletingPath = Path.Combine(canonicalRoot, $"{hash}.{Guid.NewGuid():N}.deleting");

                try
                {
                    Directory.Move(canonicalTarget, tempDeletingPath);
                    pathToPrune = tempDeletingPath;
                }
                catch (IOException)
                {
                    progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Directory is locked by a running process.", IsError: true));
                    return NpxDeleteStatus.LockedInUse;
                }
                catch (UnauthorizedAccessException)
                {
                    progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Access denied to directory.", IsError: true));
                    return NpxDeleteStatus.LockedInUse;
                }
                catch (Exception ex)
                {
                    progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, $"Unexpected error while staging deletion: {ex.Message}", IsError: true));
                    return NpxDeleteStatus.Failed;
                }
            }

            // No cancellation check after the rename: a cancel here would orphan the .deleting directory

            // Recursive deletion with attribute stripping
            try
            {
                StripReadOnlyAndHiddenAttributes(pathToPrune);
                Directory.Delete(pathToPrune, recursive: true);
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Cache directory pruned successfully."));
                return NpxDeleteStatus.Deleted;
            }
            catch (IOException)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Files locked during deletion.", IsError: true));
                return NpxDeleteStatus.LockedInUse;
            }
            catch (UnauthorizedAccessException)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, "Access denied during file deletion.", IsError: true));
                return NpxDeleteStatus.LockedInUse;
            }
            catch (Exception ex)
            {
                progress?.Report(new OperationLogEvent(DateTime.UtcNow, hash, $"Unexpected error during deletion: {ex.Message}", IsError: true));
                return NpxDeleteStatus.Failed;
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<NpxPruneResult> PruneOrphanedAsync(
        IReadOnlySet<string>? protectedHashes = null,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        var items = await ScanCacheAsync(ct).ConfigureAwait(false);
        int prunedCount = 0;
        var lockedHashes = new List<string>();

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();

            if (!item.IsEmptyOrInvalid)
            {
                continue;
            }

            if (protectedHashes != null && protectedHashes.Contains(item.Hash))
            {
                continue;
            }

            var status = await DeleteItemAsync(item.Hash, progress, ct).ConfigureAwait(false);
            if (status == NpxDeleteStatus.Deleted)
            {
                prunedCount++;
            }
            else if (status == NpxDeleteStatus.LockedInUse)
            {
                lockedHashes.Add(item.Hash);
            }
        }

        return new NpxPruneResult(prunedCount, lockedHashes);
    }

    private static long ComputeDirectorySizeSafe(DirectoryInfo root)
    {
        long total = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            try
            {
                foreach (var file in current.EnumerateFiles())
                {
                    try
                    {
                        total += file.Length;
                    }
                    catch
                    {
                    }
                }

                foreach (var subDir in current.EnumerateDirectories())
                {
                    if (!subDir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        stack.Push(subDir);
                    }
                }
            }
            catch
            {
            }
        }

        return total;
    }

    private static void StripReadOnlyAndHiddenAttributes(string targetPath)
    {
        try
        {
            if (Directory.Exists(targetPath))
            {
                try
                {
                    var rootAttrs = File.GetAttributes(targetPath);
                    if ((rootAttrs & (FileAttributes.ReadOnly | FileAttributes.Hidden)) != 0)
                    {
                        File.SetAttributes(targetPath, rootAttrs & ~(FileAttributes.ReadOnly | FileAttributes.Hidden));
                    }
                }
                catch
                {
                }
            }

            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                RecurseSubdirectories = true
            };

            foreach (var entry in Directory.EnumerateFileSystemEntries(targetPath, "*", options))
            {
                try
                {
                    var attrs = File.GetAttributes(entry);
                    if ((attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden)) != 0)
                    {
                        File.SetAttributes(entry, attrs & ~(FileAttributes.ReadOnly | FileAttributes.Hidden));
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }
}
