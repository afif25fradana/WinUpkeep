namespace WinUpkeep.Tests.Services;

using System.IO;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Tests.Fakes;

public sealed class JsonSettingsRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsFilePath;

    public JsonSettingsRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "WinUpkeepTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsFilePath = Path.Combine(_tempDir, "settings.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileDoesNotExist_ReturnsDefaultSettings()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);

        var settings = await repo.LoadSettingsAsync();

        Assert.NotNull(settings);
        Assert.Equal(1, settings.Version);
        Assert.True(settings.AutoCheckOnLaunch);
        Assert.False(settings.IncludeUnknownWinGet);
        Assert.Empty(settings.IgnoredPackages);
        Assert.Empty(settings.ProtectedNpxHashes);
    }

    [Fact]
    public async Task SaveAndLoad_RoundtripsCustomSettings_WithCaseInsensitiveLookup()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);
        var initialSettings = new AppSettings(
            version: 2,
            ignoredPackages: ["WinGet:Google.Chrome", "NpmGlobal:ESLint"],
            protectedNpxHashes: ["abc123def456"],
            autoCheckOnLaunch: false,
            includeUnknownWinGet: true);

        await repo.SaveSettingsAsync(initialSettings);
        var loaded = await repo.LoadSettingsAsync();

        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.Version);
        Assert.False(loaded.AutoCheckOnLaunch);
        Assert.True(loaded.IncludeUnknownWinGet);
        Assert.Contains("winget:google.chrome", loaded.IgnoredPackages);
        Assert.Contains("WINGET:GOOGLE.CHROME", loaded.IgnoredPackages);
        Assert.Contains("npmglobal:eslint", loaded.IgnoredPackages);
        Assert.Contains("ABC123DEF456", loaded.ProtectedNpxHashes);
    }

    [Fact]
    public async Task SaveSettingsAsync_AtomicOverwrite_ReplacesTargetFileCleanly()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);
        var firstSettings = new AppSettings(version: 1, autoCheckOnLaunch: true);
        await repo.SaveSettingsAsync(firstSettings);

        var secondSettings = new AppSettings(version: 2, autoCheckOnLaunch: false);
        await repo.SaveSettingsAsync(secondSettings);

        var loaded = await repo.LoadSettingsAsync();
        Assert.Equal(2, loaded.Version);
        Assert.False(loaded.AutoCheckOnLaunch);

        var tmpFiles = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(tmpFiles);
    }

    [Fact]
    public async Task SaveSettingsAsync_ConcurrentSaves_SerializeWithoutIOException()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);
        var tasks = Enumerable.Range(1, 10).Select(i =>
            repo.SaveSettingsAsync(new AppSettings(
                version: i,
                ignoredPackages: [$"WinGet:Package.{i}"])));

        await Task.WhenAll(tasks);

        var loaded = await repo.LoadSettingsAsync();
        Assert.NotNull(loaded);
        Assert.InRange(loaded.Version, 1, 10);
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileIsCorrupt_ReturnsDefaultSettings()
    {
        await File.WriteAllTextAsync(_settingsFilePath, "{ invalid-json: true, unterminated ");
        var repo = new JsonSettingsRepository(_settingsFilePath);

        var settings = await repo.LoadSettingsAsync();

        Assert.NotNull(settings);
        Assert.Equal(1, settings.Version);
        Assert.True(settings.AutoCheckOnLaunch);
    }

    [Fact]
    public async Task SaveSettingsAsync_WhenDirectoryCreationFails_ReleasesLockWithoutDeadlock()
    {
        var existingFilePath = Path.Combine(_tempDir, "file_blocking_dir");
        await File.WriteAllTextAsync(existingFilePath, "blocking");

        var blockedSettingsPath = Path.Combine(existingFilePath, "settings.json");
        var repo = new JsonSettingsRepository(blockedSettingsPath);

        await Assert.ThrowsAnyAsync<IOException>(() => repo.SaveSettingsAsync(new AppSettings()));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var ex = await Assert.ThrowsAnyAsync<IOException>(() => repo.SaveSettingsAsync(new AppSettings(), cts.Token));
        Assert.NotNull(ex);
    }

    [Fact]
    public void AppSettings_DeepCopy_DeepCopiesCollectionsAndOverridesBooleans()
    {
        var original = new AppSettings(
            version: 2,
            ignoredPackages: ["WinGet:Git.Git"],
            protectedNpxHashes: ["abc123"],
            autoCheckOnLaunch: true,
            includeUnknownWinGet: false);

        var cloned = original.DeepCopy(includeUnknownWinGet: true, autoCheckOnLaunch: false);

        Assert.Equal(2, cloned.Version);
        Assert.True(cloned.IncludeUnknownWinGet);
        Assert.False(cloned.AutoCheckOnLaunch);
        Assert.Contains("winget:git.git", cloned.IgnoredPackages);
        Assert.Contains("ABC123", cloned.ProtectedNpxHashes);

        cloned.IgnoredPackages.Add("WinGet:Extra");
        cloned.ProtectedNpxHashes.Add("extra");

        Assert.DoesNotContain("WinGet:Extra", original.IgnoredPackages);
        Assert.DoesNotContain("extra", original.ProtectedNpxHashes);
    }

    [Fact]
    public void AppSettings_WithExpression_DeepCopiesCollectionsAndPreservesOrdinalIgnoreCase()
    {
        var original = new AppSettings(
            version: 2,
            ignoredPackages: ["WinGet:Git.Git"],
            protectedNpxHashes: ["abc123"],
            autoCheckOnLaunch: true,
            includeUnknownWinGet: false);

        var cloned = original with { IncludeUnknownWinGet = true };

        Assert.True(cloned.IncludeUnknownWinGet);
        Assert.False(original.IncludeUnknownWinGet);
        Assert.NotSame(original.IgnoredPackages, cloned.IgnoredPackages);
        Assert.NotSame(original.ProtectedNpxHashes, cloned.ProtectedNpxHashes);
        Assert.Equal(StringComparer.OrdinalIgnoreCase, cloned.IgnoredPackages.Comparer);
        Assert.Equal(StringComparer.OrdinalIgnoreCase, cloned.ProtectedNpxHashes.Comparer);
        Assert.Contains("WINGET:GIT.GIT", cloned.IgnoredPackages);
        Assert.Contains("ABC123", cloned.ProtectedNpxHashes);

        cloned.IgnoredPackages.Add("WinGet:Extra");
        cloned.ProtectedNpxHashes.Add("extra");

        Assert.DoesNotContain("WinGet:Extra", original.IgnoredPackages);
        Assert.DoesNotContain("extra", original.ProtectedNpxHashes);
    }

    [Fact]
    public async Task UpdateAsync_ConcurrentUpdates_PreserveAllDisjointMutations()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);

        var ignoreTasks = Enumerable.Range(1, 10).Select(i =>
            repo.UpdateAsync(current =>
            {
                var next = new HashSet<string>(current.IgnoredPackages, StringComparer.OrdinalIgnoreCase)
                {
                    $"WinGet:Pkg.{i}"
                };
                return current with { IgnoredPackages = next };
            }));

        var protectTasks = Enumerable.Range(1, 10).Select(i =>
            repo.UpdateAsync(current =>
            {
                var next = new HashSet<string>(current.ProtectedNpxHashes, StringComparer.OrdinalIgnoreCase)
                {
                    $"hash_{i}"
                };
                return current with { ProtectedNpxHashes = next };
            }));

        await Task.WhenAll(ignoreTasks.Concat(protectTasks));

        var loaded = await repo.LoadSettingsAsync();
        Assert.Equal(10, loaded.IgnoredPackages.Count);
        Assert.Equal(10, loaded.ProtectedNpxHashes.Count);
    }

    [Fact]
    public async Task UpdateAsync_WhenFileIsCorrupt_FailsLoudAndDoesNotOverwriteWithDefaults()
    {
        const string corruptContent = "{ invalid-json: true, unterminated ";
        await File.WriteAllTextAsync(_settingsFilePath, corruptContent);
        var repo = new JsonSettingsRepository(_settingsFilePath);

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            repo.UpdateAsync(current => current with { IncludeUnknownWinGet = true }));

        string fileAfter = await File.ReadAllTextAsync(_settingsFilePath);
        Assert.Equal(corruptContent, fileAfter);
    }

    [Fact]
    public async Task UpdateAsync_ReturnedSettings_DoNotAliasPersistedState()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);

        var updated = await repo.UpdateAsync(current =>
        {
            var next = new HashSet<string>(current.IgnoredPackages, StringComparer.OrdinalIgnoreCase)
            {
                "WinGet:Git.Git"
            };
            return current with { IgnoredPackages = next };
        });

        updated.IgnoredPackages.Add("WinGet:Tampered");

        var reloaded = await repo.LoadSettingsAsync();
        Assert.Single(reloaded.IgnoredPackages);
        Assert.Contains("WinGet:Git.Git", reloaded.IgnoredPackages);
        Assert.DoesNotContain("WinGet:Tampered", reloaded.IgnoredPackages);
    }

    [Fact]
    public async Task LoadSettingsAsync_ConcurrentWithUpdateAsync_NeverReturnsDefaultFallback()
    {
        var repo = new JsonSettingsRepository(_settingsFilePath);
        await repo.SaveSettingsAsync(new AppSettings(autoCheckOnLaunch: false, ignoredPackages: ["WinGet:Seed"]));

        var updates = Enumerable.Range(1, 8).Select(i =>
            repo.UpdateAsync(current =>
            {
                var next = new HashSet<string>(current.IgnoredPackages, StringComparer.OrdinalIgnoreCase)
                {
                    $"WinGet:Item.{i}"
                };
                return current with { IgnoredPackages = next };
            }));

        var loads = Enumerable.Range(1, 8).Select(_ => repo.LoadSettingsAsync());

        await Task.WhenAll(updates);
        var loadedResults = await Task.WhenAll(loads);

        foreach (var result in loadedResults)
        {
            Assert.False(result.AutoCheckOnLaunch);
            Assert.Contains("WinGet:Seed", result.IgnoredPackages);
        }
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileIsCorruptAndProgressProvided_LogsWarningAndReturnsDefaults()
    {
        await File.WriteAllTextAsync(_settingsFilePath, "{ corrupt-json: [");
        var repo = new JsonSettingsRepository(_settingsFilePath);
        var log = new CollectingProgress<OperationLogEvent>();

        var settings = await repo.LoadSettingsAsync(log);

        Assert.NotNull(settings);
        Assert.Equal(1, settings.Version);
        Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("JsonException", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileIsLockedAndProgressProvided_LogsWarningAndReturnsDefaults()
    {
        await File.WriteAllTextAsync(_settingsFilePath, "{}");
        using var exclusiveLock = new FileStream(_settingsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var repo = new JsonSettingsRepository(_settingsFilePath);
        var log = new CollectingProgress<OperationLogEvent>();

        var settings = await repo.LoadSettingsAsync(log);

        Assert.NotNull(settings);
        Assert.Equal(1, settings.Version);
        Assert.Contains(log.Items, e => e.IsError && e.Message.Contains("IOException", StringComparison.OrdinalIgnoreCase));
    }
}
