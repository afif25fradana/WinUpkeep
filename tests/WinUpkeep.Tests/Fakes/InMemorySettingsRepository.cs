namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class InMemorySettingsRepository : ISettingsRepository
{
    public InMemorySettingsRepository(AppSettings? settings = null)
    {
        Settings = settings ?? new AppSettings();
    }

    public AppSettings Settings { get; private set; }

    public int SaveCount { get; private set; }

    public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Settings);
    }

    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SaveCount++;
        Settings = settings;
        return Task.CompletedTask;
    }
}
