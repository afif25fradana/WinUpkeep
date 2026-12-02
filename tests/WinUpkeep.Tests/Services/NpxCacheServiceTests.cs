namespace WinUpkeep.Tests.Services;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class NpxCacheServiceTests : IDisposable
{
    private readonly string _tempCacheRoot;

    public NpxCacheServiceTests()
    {
        _tempCacheRoot = Path.Combine(Path.GetTempPath(), "WinUpkeep_Test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempCacheRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempCacheRoot))
            {
                // Unset read-only attributes before deleting
                foreach (var file in Directory.EnumerateFiles(_tempCacheRoot, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(_tempCacheRoot, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup
        }
    }

    [Fact]
    public async Task ScanCacheAsync_NpxPackagesArray_ParsesPackageNamesAndSize()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "abc12345");
        Directory.CreateDirectory(hashDir);
        var pkgJson = new
        {
            _npx = new
            {
                packages = new[] { "chrome-devtools-mcp@latest", "typescript@5.0.0" }
            }
        };
        await File.WriteAllTextAsync(Path.Combine(hashDir, "package.json"), JsonSerializer.Serialize(pkgJson));
        await File.WriteAllBytesAsync(Path.Combine(hashDir, "payload.bin"), new byte[256]);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        var item = Assert.Single(items);
        Assert.Equal("abc12345", item.Hash);
        Assert.Equal(2, item.Packages.Count);
        Assert.Contains("chrome-devtools-mcp@latest", item.Packages);
        Assert.Contains("typescript@5.0.0", item.Packages);
        Assert.False(item.IsEmptyOrInvalid);
        Assert.False(item.IsProtected);
        Assert.True(item.TotalSizeBytes >= 256);
    }

    [Fact]
    public async Task ScanCacheAsync_DependenciesDictionaryFallback_ParsesPackageNames()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "fallback123");
        Directory.CreateDirectory(hashDir);
        var pkgJson = new
        {
            dependencies = new Dictionary<string, string>
            {
                ["cowsay"] = "^1.5.0",
                ["cowsay2"] = "^2.0.0"
            }
        };
        await File.WriteAllTextAsync(Path.Combine(hashDir, "package.json"), JsonSerializer.Serialize(pkgJson));

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        var item = Assert.Single(items);
        Assert.Equal("fallback123", item.Hash);
        Assert.Equal(2, item.Packages.Count);
        Assert.Contains("cowsay", item.Packages);
        Assert.Contains("cowsay2", item.Packages);
        Assert.False(item.IsEmptyOrInvalid);
    }

    [Fact]
    public async Task ScanCacheAsync_EmptyOrInvalidFolder_FlagsIsEmptyOrInvalidTrue()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "emptyFolder");
        Directory.CreateDirectory(hashDir);
        await File.WriteAllTextAsync(Path.Combine(hashDir, "package.json"), "{}");

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        var item = Assert.Single(items);
        Assert.Equal("emptyFolder", item.Hash);
        Assert.Empty(item.Packages);
        Assert.True(item.IsEmptyOrInvalid);
    }

    [Fact]
    public async Task ScanCacheAsync_ReparsePointDirectory_SkipsNtfsDirectoryJunctions()
    {
        var targetDir = Path.Combine(_tempCacheRoot, "junctionTarget");
        Directory.CreateDirectory(targetDir);
        await File.WriteAllTextAsync(Path.Combine(targetDir, "package.json"), "{\"dependencies\":{\"targetPkg\":\"1.0.0\"}}");

        var junctionPath = Path.Combine(_tempCacheRoot, "junctionLink");

        // Create authentic NTFS directory junction via mklink /J
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{targetDir}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
        process?.WaitForExit();

        var junctionInfo = new DirectoryInfo(junctionPath);
        if (!junctionInfo.Exists || !junctionInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            Assert.Fail($"Could not create an NTFS directory junction at '{junctionPath}', so the reparse-point skip is unverified on this host.");
        }

        try
        {
            var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
            var items = await service.ScanCacheAsync();

            // junctionTarget should be found, but junctionLink must be skipped
            Assert.Contains(items, i => i.Hash == "junctionTarget");
            Assert.DoesNotContain(items, i => i.Hash == "junctionLink");
        }
        finally
        {
            try { Directory.Delete(junctionPath); } catch { }
        }
    }

    [Fact]
    public async Task ScanCacheAsync_InterruptedDeletingFolder_IdentifiesInterruptedDeletion()
    {
        var deletingDir = Path.Combine(_tempCacheRoot, "abc123.deleting");
        Directory.CreateDirectory(deletingDir);
        await File.WriteAllBytesAsync(Path.Combine(deletingDir, "leftover.tmp"), new byte[64]);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        var item = Assert.Single(items);
        Assert.Equal("abc123.deleting", item.Hash);
        Assert.True(item.IsEmptyOrInvalid);
        Assert.Contains(item.Packages, p => p.Contains("Interrupted Deletion"));
        Assert.True(item.TotalSizeBytes >= 64);
    }

    [Fact]
    public async Task DeleteItemAsync_ValidHash_RenamesAndDeletesRecursively()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "toDelete");
        Directory.CreateDirectory(hashDir);
        await File.WriteAllTextAsync(Path.Combine(hashDir, "file.txt"), "data");

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var status = await service.DeleteItemAsync("toDelete");

        Assert.Equal(NpxDeleteStatus.Deleted, status);
        Assert.False(Directory.Exists(hashDir));
    }

    [Theory]
    [InlineData("..\\traversal")]
    [InlineData("../traversal")]
    [InlineData("/rooted")]
    [InlineData("has/slash")]
    [InlineData("has\\slash")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DeleteItemAsync_TraversalTokensOrRootedPath_RejectsAndReturnsFailed(string unsafeHash)
    {
        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var status = await service.DeleteItemAsync(unsafeHash);

        Assert.Equal(NpxDeleteStatus.Failed, status);
    }

    [Fact]
    public async Task DeleteItemAsync_OpenExclusiveFileLock_CatchesIOExceptionAndReturnsLockedInUse()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "lockedDir");
        Directory.CreateDirectory(hashDir);
        var lockedFilePath = Path.Combine(hashDir, "lockedFile.bin");
        await File.WriteAllBytesAsync(lockedFilePath, new byte[128]);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);

        // Open exclusive write lock on lockedFile.bin
        using (var stream = new FileStream(lockedFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var status = await service.DeleteItemAsync("lockedDir");
            Assert.Equal(NpxDeleteStatus.LockedInUse, status);
        }

        // Verify folder still exists (either original or temp deleting path)
        Assert.True(Directory.Exists(hashDir) || Directory.EnumerateDirectories(_tempCacheRoot, "lockedDir*.deleting").Any());
    }

    [Fact]
    public async Task DeleteItemAsync_AbsolutePathOutsideRoot_RejectsAndLeavesDirectoryIntact()
    {
        string outsideDir = Path.Combine(Path.GetTempPath(), "WinUpkeep_Outside_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);

        try
        {
            var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
            var status = await service.DeleteItemAsync(outsideDir);

            Assert.Equal(NpxDeleteStatus.Failed, status);
            Assert.True(Directory.Exists(outsideDir), "A directory outside the cache root must never be deleted");
        }
        finally
        {
            try { Directory.Delete(outsideDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DeleteItemAsync_NonExistentHash_ReturnsNotFound()
    {
        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var status = await service.DeleteItemAsync("nonExistentHash");

        Assert.Equal(NpxDeleteStatus.NotFound, status);
    }

    [Fact]
    public async Task PruneOrphanedAsync_PrunesOnlyEmptyOrInvalid_PreservesValidAndProtectedHashes()
    {
        // 1. Valid folder
        var validDir = Path.Combine(_tempCacheRoot, "validHash");
        Directory.CreateDirectory(validDir);
        await File.WriteAllTextAsync(Path.Combine(validDir, "package.json"),
            "{\"_npx\":{\"packages\":[\"valid-pkg@1.0.0\"]}}");

        // 2. Empty but protected
        var protectedDir = Path.Combine(_tempCacheRoot, "protectedEmpty");
        Directory.CreateDirectory(protectedDir);

        // 3. Empty orphaned
        var orphanedDir = Path.Combine(_tempCacheRoot, "orphanedEmpty");
        Directory.CreateDirectory(orphanedDir);

        // 4. Interrupted deleting
        var interruptedDir = Path.Combine(_tempCacheRoot, "leftover.deleting");
        Directory.CreateDirectory(interruptedDir);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var protectedSet = new HashSet<string> { "protectedEmpty" };

        var pruneResult = await service.PruneOrphanedAsync(protectedSet);

        Assert.Equal(2, pruneResult.DeletedCount);
        Assert.Empty(pruneResult.LockedHashes);

        Assert.True(Directory.Exists(validDir), "Valid directory should be preserved");
        Assert.True(Directory.Exists(protectedDir), "Protected empty directory should be preserved");
        Assert.False(Directory.Exists(orphanedDir), "Orphaned empty directory should be deleted");
        Assert.False(Directory.Exists(interruptedDir), "Interrupted deleting directory should be deleted");
    }

    [Fact]
    public async Task DeleteItemAsync_ExistingDeletingFolderLocked_DoesNotPerformSecondaryRename()
    {
        var deletingDir = Path.Combine(_tempCacheRoot, "locked.deleting");
        Directory.CreateDirectory(deletingDir);
        var lockedFile = Path.Combine(deletingDir, "locked.tmp");
        await File.WriteAllBytesAsync(lockedFile, new byte[16]);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);

        using (var stream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var status = await service.DeleteItemAsync("locked.deleting");
            Assert.Equal(NpxDeleteStatus.LockedInUse, status);
        }

        // Must remain at locked.deleting; no secondary move to locked.deleting.<guid>.deleting
        Assert.True(Directory.Exists(deletingDir), "Directory should still exist at original path");
        Assert.Empty(Directory.EnumerateDirectories(_tempCacheRoot, "*deleting*deleting*"));
    }

    [Fact]
    public async Task DeleteItemAsync_ReadOnlyAndHiddenAttributes_StripsAttributesAndDeletes()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "attrsTarget");
        Directory.CreateDirectory(hashDir);
        var subDir = Path.Combine(hashDir, "nestedDir");
        Directory.CreateDirectory(subDir);
        var fileInSub = Path.Combine(subDir, "readOnlyHidden.txt");
        await File.WriteAllTextAsync(fileInSub, "content");

        // Set ReadOnly and Hidden attributes on both directory and file
        File.SetAttributes(subDir, FileAttributes.Directory | FileAttributes.ReadOnly | FileAttributes.Hidden);
        File.SetAttributes(fileInSub, FileAttributes.ReadOnly | FileAttributes.Hidden);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var status = await service.DeleteItemAsync("attrsTarget");

        Assert.Equal(NpxDeleteStatus.Deleted, status);
        Assert.False(Directory.Exists(hashDir));
    }

    [Fact]
    public async Task DeleteItemAsync_RootWithTrailingSeparator_PassesContainmentCheckAndDeletes()
    {
        var targetDir = Path.Combine(_tempCacheRoot, "trailingRootTest");
        Directory.CreateDirectory(targetDir);
        await File.WriteAllTextAsync(Path.Combine(targetDir, "sample.txt"), "data");

        // Pass root override with trailing directory separator
        string rootWithTrailing = _tempCacheRoot + Path.DirectorySeparatorChar;
        var service = new NpxCacheService(cacheRootOverride: rootWithTrailing);
        var status = await service.DeleteItemAsync("trailingRootTest");

        Assert.Equal(NpxDeleteStatus.Deleted, status);
        Assert.False(Directory.Exists(targetDir));
    }

    [Fact]
    public async Task GetResolvedRootAsync_DirectNodeResolved_ResolvesNpmCacheNpxDirectory()
    {
        var cachePath = Path.Combine(_tempCacheRoot, "npmCache");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, cachePath, ""));

        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));
        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(Path.Combine(cachePath, "_npx"), resolved);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal("C:\\nodejs\\node.exe", invocation.FileName);
        if (!string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            Assert.Equal(Environment.SystemDirectory, invocation.WorkingDirectory);
        }
        Assert.Equal(new[] { "C:\\nodejs\\npm-cli.js", "config", "get", "cache" }, invocation.Arguments);
    }

    [Fact]
    public async Task GetResolvedRootAsync_WhenNodeResolverReturnsNull_FallsBackToCmdExeOnWindows()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var cachePath = Path.Combine(_tempCacheRoot, "npmCmdCache");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, cachePath, ""));

        var service = new NpxCacheService(processRunner: fakeRunner, nodeResolver: () => (null, null));
        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(Path.Combine(cachePath, "_npx"), resolved);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(NodeCliResolution.ResolveCmdExe(), invocation.FileName);
        Assert.Equal(new[] { "/d", "/s", "/c", "npm config get cache" }, invocation.Arguments);
    }

    [Fact]
    public async Task GetResolvedRootAsync_WhenNodeExeThrowsWin32Exception_FallsBackToCmdExeOnWindows()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var cachePath = Path.Combine(_tempCacheRoot, "npmCmdFallbackCache");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (file == "C:\\missing\\node.exe")
            {
                throw new Win32Exception("node not found");
            }
            return new ProcessResult(0, cachePath, "");
        });

        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\missing\\node.exe", "C:\\missing\\npm-cli.js"));
        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(Path.Combine(cachePath, "_npx"), resolved);
        Assert.Equal(2, fakeRunner.Invocations.Count);
        Assert.Equal("C:\\missing\\node.exe", fakeRunner.Invocations[0].FileName);
        Assert.Equal(NodeCliResolution.ResolveCmdExe(), fakeRunner.Invocations[1].FileName);
        Assert.Equal(new[] { "/d", "/s", "/c", "npm config get cache" }, fakeRunner.Invocations[1].Arguments);
    }

    [Fact]
    public async Task GetResolvedRootAsync_AllCandidatesFailWithWin32Exception_ReturnsDefaultFallback()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new Win32Exception("File not found"));

        var service = new NpxCacheService(processRunner: fakeRunner);
        var resolved = await service.GetResolvedRootAsync();

        var expectedFallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "npm-cache",
            "_npx");

        Assert.Equal(expectedFallback, resolved);
    }

    [Fact]
    public async Task GetResolvedRootAsync_Canceled_DoesNotSwallowOperationCanceledException()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new OperationCanceledException());

        var service = new NpxCacheService(processRunner: fakeRunner);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetResolvedRootAsync(cts.Token));
    }

    [Fact]
    public async Task GetResolvedRootAsync_SetsNpmUpdateNotifierFalse()
    {
        var cachePath = Path.Combine(_tempCacheRoot, "npmEnvCache");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, cachePath, ""));

        var service = new NpxCacheService(processRunner: fakeRunner);
        await service.GetResolvedRootAsync();

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.NotNull(invocation.EnvironmentVariables);
        Assert.Equal("false", invocation.EnvironmentVariables["NPM_CONFIG_UPDATE_NOTIFIER"]);
    }

    [Fact]
    public async Task DeleteItemAsync_NestedReadOnlyDirectoryJunction_DeletesEntryAndPreservesExternalTarget()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        string externalTarget = Path.Combine(Path.GetTempPath(), "WinUpkeep_JuncTarget_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(externalTarget);
        string sentinelFile = Path.Combine(externalTarget, "sentinel.txt");
        await File.WriteAllTextAsync(sentinelFile, "keep-me");

        string hashDir = Path.Combine(_tempCacheRoot, "nestedJunctionHash");
        string nestedParent = Path.Combine(hashDir, "node_modules", ".bin");
        Directory.CreateDirectory(nestedParent);
        string junctionPath = Path.Combine(nestedParent, "linkedPkg");

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{externalTarget}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
        process?.WaitForExit();

        var junctionInfo = new DirectoryInfo(junctionPath);
        if (!junctionInfo.Exists || !junctionInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            Assert.Fail($"Could not create an NTFS directory junction at '{junctionPath}'.");
        }

        File.SetAttributes(junctionPath, junctionInfo.Attributes | FileAttributes.ReadOnly | FileAttributes.Hidden);

        try
        {
            var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
            var status = await service.DeleteItemAsync("nestedJunctionHash");

            Assert.Equal(NpxDeleteStatus.Deleted, status);
            Assert.False(Directory.Exists(hashDir));
            Assert.True(File.Exists(sentinelFile), "Files inside the external junction target must remain untouched.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(junctionPath))
                {
                    File.SetAttributes(junctionPath, File.GetAttributes(junctionPath) & ~FileAttributes.ReadOnly);
                    Directory.Delete(junctionPath, recursive: false);
                }
            }
            catch { }

            try
            {
                if (Directory.Exists(externalTarget))
                {
                    Directory.Delete(externalTarget, recursive: true);
                }
            }
            catch { }
        }
    }

    [Fact]
    public async Task ScanCacheAsync_CorruptPackageJson_FlagsIsEmptyOrInvalidTrue()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "corruptJsonHash");
        Directory.CreateDirectory(hashDir);
        await File.WriteAllTextAsync(Path.Combine(hashDir, "package.json"), "{ invalid-json ");

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        var item = Assert.Single(items);
        Assert.Equal("corruptJsonHash", item.Hash);
        Assert.True(item.IsEmptyOrInvalid);
        Assert.Empty(item.Packages);
    }

    [Fact]
    public async Task ScanCacheAsync_LockedPackageJson_SkipsEntryWithoutMarkingPrunable()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "lockedPkgJsonHash");
        Directory.CreateDirectory(hashDir);
        var pkgJsonPath = Path.Combine(hashDir, "package.json");
        await File.WriteAllTextAsync(pkgJsonPath, "{\"_npx\":{\"packages\":[\"cowsay@1.0.0\"]}}");

        using var exclusiveLock = new FileStream(pkgJsonPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        Assert.Empty(items);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public async Task DeleteItemAsync_DotAndDotDot_RejectsAndReturnsFailed(string dotHash)
    {
        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var status = await service.DeleteItemAsync(dotHash);

        Assert.Equal(NpxDeleteStatus.Failed, status);
        Assert.True(Directory.Exists(_tempCacheRoot));
    }

    [Fact]
    public async Task DeleteItemAsync_NestedFileSymlink_DeletesEntryAndPreservesExternalTarget()
    {
        string externalFile = Path.Combine(Path.GetTempPath(), "WinUpkeep_SymlinkTarget_" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(externalFile, "keep-file-target");

        string hashDir = Path.Combine(_tempCacheRoot, "fileSymlinkHash");
        string nestedDir = Path.Combine(hashDir, "node_modules", ".bin");
        Directory.CreateDirectory(nestedDir);
        string linkPath = Path.Combine(nestedDir, "tool.cmd");

        try
        {
            try
            {
                File.CreateSymbolicLink(linkPath, externalFile);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase))
                {
                    throw;
                }

                return;
            }

            var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
            var status = await service.DeleteItemAsync("fileSymlinkHash");

            Assert.Equal(NpxDeleteStatus.Deleted, status);
            Assert.False(Directory.Exists(hashDir));
            Assert.True(File.Exists(externalFile));
        }
        finally
        {
            try { if (File.Exists(externalFile)) File.Delete(externalFile); } catch { }
        }
    }

    [Fact]
    public async Task PruneOrphanedAsync_WhenOrphanedFolderLocked_ReturnsNonEmptyLockedHashes()
    {
        var lockedOrphanDir = Path.Combine(_tempCacheRoot, "lockedOrphan");
        Directory.CreateDirectory(lockedOrphanDir);
        var lockedFile = Path.Combine(lockedOrphanDir, "inuse.bin");
        await File.WriteAllBytesAsync(lockedFile, new byte[64]);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);

        using (var _ = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await service.PruneOrphanedAsync(new HashSet<string>());

            Assert.Equal(0, result.DeletedCount);
            Assert.Contains("lockedOrphan", result.LockedHashes);
        }
    }

    [Fact]
    public void ComputeDirectorySizeSafe_WhenCancelled_ThrowsOperationCanceledException()
    {
        var subDir = Path.Combine(_tempCacheRoot, "cancelScan");
        Directory.CreateDirectory(subDir);
        File.WriteAllBytes(Path.Combine(subDir, "data.bin"), new byte[32]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            NpxCacheService.ComputeDirectorySizeSafe(new DirectoryInfo(_tempCacheRoot), cts.Token));
    }

    [Fact]
    public async Task GetResolvedRootAsync_SecondCall_UsesCachedRootWithoutInvokingProcessRunner()
    {
        var cachePath = Path.Combine(_tempCacheRoot, "cachedNpmRoot");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, cachePath, ""));
        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var first = await service.GetResolvedRootAsync();
        var second = await service.GetResolvedRootAsync();

        Assert.Equal(Path.Combine(cachePath, "_npx"), first);
        Assert.Equal(first, second);
        Assert.Single(fakeRunner.Invocations);
    }

    [Fact]
    public async Task GetResolvedRootAsync_NonZeroExitCode_ReturnsDefaultFallback()
    {
        var cachePath = Path.Combine(_tempCacheRoot, "nonZeroRoot");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(1, cachePath, "npm error"));
        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(GetExpectedDefaultFallback(), resolved);
        Assert.Single(fakeRunner.Invocations);
    }

    [Fact]
    public async Task GetResolvedRootAsync_TimedOutResult_ReturnsDefaultFallback()
    {
        var cachePath = Path.Combine(_tempCacheRoot, "timedOutRoot");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, cachePath, "", TimedOut: true));
        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(GetExpectedDefaultFallback(), resolved);
        Assert.Single(fakeRunner.Invocations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    public async Task GetResolvedRootAsync_EmptyOrWhitespaceStdout_ReturnsDefaultFallback(string stdout)
    {
        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, stdout, ""));
        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(GetExpectedDefaultFallback(), resolved);
    }

    [Fact]
    public async Task GetResolvedRootAsync_NonExistentStdoutDirectory_ReturnsDefaultFallback()
    {
        var missingPath = Path.Combine(_tempCacheRoot, "does-not-exist");
        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, missingPath, ""));
        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(GetExpectedDefaultFallback(), resolved);
    }

    [Fact]
    public async Task GetResolvedRootAsync_MultiLineStdout_UsesFirstNonEmptyLine()
    {
        var cachePath = Path.Combine(_tempCacheRoot, "multiLineRoot");
        Directory.CreateDirectory(cachePath);

        var fakeRunner = new FakeProcessRunner((_, _) =>
            new ProcessResult(0, $"\r\n{cachePath}\r\nwarning: extra output\n", ""));
        var service = new NpxCacheService(
            processRunner: fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var resolved = await service.GetResolvedRootAsync();

        Assert.Equal(Path.Combine(cachePath, "_npx"), resolved);
    }

    [Fact]
    public async Task GetResolvedRootAsync_WhenNodeExeThrowsFileNotFoundException_FallsBackToCmdAndDefault()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var cachePath = Path.Combine(_tempCacheRoot, "fnfFallback");
        Directory.CreateDirectory(cachePath);

        var fallbackRunner = new FakeProcessRunner((file, _) =>
        {
            if (file == "C:\\missing\\node.exe")
            {
                throw new FileNotFoundException("node.exe missing");
            }

            return new ProcessResult(0, cachePath, "");
        });

        var serviceWithCmd = new NpxCacheService(
            processRunner: fallbackRunner,
            nodeResolver: () => ("C:\\missing\\node.exe", "C:\\missing\\npm-cli.js"));

        Assert.Equal(Path.Combine(cachePath, "_npx"), await serviceWithCmd.GetResolvedRootAsync());
        Assert.Equal(2, fallbackRunner.Invocations.Count);

        var allFailRunner = new FakeProcessRunner((_, _) => throw new FileNotFoundException("missing"));
        var serviceAllFail = new NpxCacheService(
            processRunner: allFailRunner,
            nodeResolver: () => ("C:\\missing\\node.exe", "C:\\missing\\npm-cli.js"));

        Assert.Equal(GetExpectedDefaultFallback(), await serviceAllFail.GetResolvedRootAsync());
        Assert.Equal(2, allFailRunner.Invocations.Count);
    }

    [Fact]
    public async Task ScanCacheAsync_WhenRootDoesNotExist_ReturnsEmptyList()
    {
        var missingRoot = Path.Combine(_tempCacheRoot, "missingRoot");
        var service = new NpxCacheService(cacheRootOverride: missingRoot);

        var items = await service.ScanCacheAsync();

        Assert.Empty(items);
    }

    [Fact]
    public async Task ScanCacheAsync_MissingPackageJson_FlagsIsEmptyOrInvalidTrue()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "noPackageJsonHash");
        Directory.CreateDirectory(hashDir);
        await File.WriteAllBytesAsync(Path.Combine(hashDir, "stray.bin"), new byte[48]);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var items = await service.ScanCacheAsync();

        var item = Assert.Single(items);
        Assert.Equal("noPackageJsonHash", item.Hash);
        Assert.True(item.IsEmptyOrInvalid);
        Assert.Empty(item.Packages);
        Assert.True(item.TotalSizeBytes >= 48);
    }

    [Fact]
    public async Task DeleteItemAsync_TargetIsReparsePoint_RefusesToDeleteAndPreservesTarget()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        var externalTarget = Path.Combine(Path.GetTempPath(), "WinUpkeep_TargetJunc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(externalTarget);
        var sentinel = Path.Combine(externalTarget, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "safe");

        var junctionPath = Path.Combine(_tempCacheRoot, "reparseHash");
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{externalTarget}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
        process?.WaitForExit();

        var junctionInfo = new DirectoryInfo(junctionPath);
        if (!junctionInfo.Exists || !junctionInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            Assert.Fail($"Could not create an NTFS directory junction at '{junctionPath}'.");
        }

        try
        {
            var log = new CollectingProgress<OperationLogEvent>();
            var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);

            var status = await service.DeleteItemAsync("reparseHash", log);

            Assert.Equal(NpxDeleteStatus.Failed, status);
            Assert.True(Directory.Exists(junctionPath));
            Assert.True(File.Exists(sentinel));
            Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { if (Directory.Exists(junctionPath)) Directory.Delete(junctionPath, recursive: false); } catch { }
            try { if (Directory.Exists(externalTarget)) Directory.Delete(externalTarget, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DeleteItemAsync_InvalidFileNameChars_RejectsAndReportsError()
    {
        var invalidHash = "bad*hash";
        var log = new CollectingProgress<OperationLogEvent>();
        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);

        var status = await service.DeleteItemAsync(invalidHash, log);

        Assert.Equal(NpxDeleteStatus.Failed, status);
        var entry = Assert.Single(log.Items);
        Assert.True(entry.IsError);
        Assert.Equal(invalidHash, entry.PackageId);
    }

    [Fact]
    public async Task DeleteItemAsync_UnauthorizedAccessOnDirectory_ReturnsLockedInUse()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        // Use .deleting so staging rename is skipped and the directory stays at a fixed path for ACL cleanup.
        var hashDir = Path.Combine(_tempCacheRoot, "aclDenied.deleting");
        Directory.CreateDirectory(hashDir);
        var innerFile = Path.Combine(hashDir, "data.txt");
        await File.WriteAllTextAsync(innerFile, "data");

        var currentUser = WindowsIdentity.GetCurrent().User!;
        var denyDeleteChild = new FileSystemAccessRule(currentUser, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
        var denyDeleteFile = new FileSystemAccessRule(currentUser, FileSystemRights.Delete, AccessControlType.Deny);

        var dirInfo = new DirectoryInfo(hashDir);
        var dirSecurity = dirInfo.GetAccessControl();
        dirSecurity.AddAccessRule(denyDeleteChild);
        dirInfo.SetAccessControl(dirSecurity);

        var fileInfo = new FileInfo(innerFile);
        var fileSecurity = fileInfo.GetAccessControl();
        fileSecurity.AddAccessRule(denyDeleteFile);
        fileInfo.SetAccessControl(fileSecurity);

        try
        {
            var log = new CollectingProgress<OperationLogEvent>();
            var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);

            var status = await service.DeleteItemAsync("aclDenied.deleting", log);

            Assert.Equal(NpxDeleteStatus.LockedInUse, status);
            Assert.True(Directory.Exists(hashDir));
            Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("Access denied", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (File.Exists(innerFile))
            {
                var restoreFile = fileInfo.GetAccessControl();
                restoreFile.RemoveAccessRule(denyDeleteFile);
                fileInfo.SetAccessControl(restoreFile);
            }

            if (Directory.Exists(hashDir))
            {
                var restoreDir = dirInfo.GetAccessControl();
                restoreDir.RemoveAccessRule(denyDeleteChild);
                dirInfo.SetAccessControl(restoreDir);
            }
        }
    }

    [Fact]
    public async Task DeleteItemAsync_RootTargetHasReadOnlyAndHiddenAttributes_StripsAttributesAndDeletes()
    {
        var hashDir = Path.Combine(_tempCacheRoot, "rootAttrsTarget");
        Directory.CreateDirectory(hashDir);
        await File.WriteAllTextAsync(Path.Combine(hashDir, "file.txt"), "data");

        File.SetAttributes(hashDir, FileAttributes.Directory | FileAttributes.ReadOnly | FileAttributes.Hidden);

        var service = new NpxCacheService(cacheRootOverride: _tempCacheRoot);
        var status = await service.DeleteItemAsync("rootAttrsTarget");

        Assert.Equal(NpxDeleteStatus.Deleted, status);
        Assert.False(Directory.Exists(hashDir));
    }

    private static string GetExpectedDefaultFallback() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "npm-cache",
            "_npx");
}
