namespace WinUpkeep.Core.Services;

using System.IO;
using System.Text.Json;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class JsonSettingsRepository : ISettingsRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsFilePath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonSettingsRepository(string? settingsFilePath = null)
    {
        _settingsFilePath = !string.IsNullOrWhiteSpace(settingsFilePath)
            ? settingsFilePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinUpkeep", "user_settings.json");
    }

    public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) =>
        LoadSettingsAsync(log: null, ct);

    public async Task<AppSettings> LoadSettingsAsync(IProgress<OperationLogEvent>? log, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await LoadCoreAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            log?.Report(new OperationLogEvent(
                DateTime.UtcNow,
                "Settings",
                $"Failed to load settings ({ex.GetType().Name}: {ex.Message}); using defaults.",
                IsError: true));
            return new AppSettings();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SaveCoreAsync(settings.DeepCopy(), ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> mutator, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutator);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await LoadCoreAsync(ct).ConfigureAwait(false);
            var updated = mutator(current.DeepCopy()) ?? throw new InvalidOperationException("Settings mutator returned null.");
            var toSave = updated.DeepCopy();
            await SaveCoreAsync(toSave, ct).ConfigureAwait(false);
            return toSave.DeepCopy();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<AppSettings> LoadCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(_settingsFilePath))
        {
            return new AppSettings();
        }

        await using var stream = new FileStream(_settingsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, ct).ConfigureAwait(false);
        return (settings ?? new AppSettings()).DeepCopy();
    }

    private async Task SaveCoreAsync(AppSettings settings, CancellationToken ct)
    {
        string? tempPath = null;

        try
        {
            var directory = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";

            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct).ConfigureAwait(false);
            }

            const int maxMoveAttempts = 4;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, _settingsFilePath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < maxMoveAttempts)
                {
                    await Task.Delay(25 * attempt, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
