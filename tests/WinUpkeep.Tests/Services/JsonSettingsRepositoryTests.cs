namespace WinUpkeep.Tests.Services;

using System.IO;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;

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
}
