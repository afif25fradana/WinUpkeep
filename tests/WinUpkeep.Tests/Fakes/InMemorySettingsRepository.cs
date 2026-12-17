namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class InMemorySettingsRepository : ISettingsRepository
{
    private readonly Lock _sync = new();
    private AppSettings _settings;

    public InMemorySettingsRepository(AppSettings? settings = null)
    {
        _settings = settings is not null ? settings with { } : new AppSettings();
    }

    public AppSettings Settings
    {
        get
        {
            lock (_sync)
            {
                return _settings with { };
            }
        }
    }

    public int SaveCount { get; private set; }

    public Exception? NextUpdateException { get; set; }

    public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync)
        {
            return Task.FromResult(_settings with { });
        }
    }

    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(settings);
        lock (_sync)
        {
            SaveCount++;
            _settings = settings with { };
        }

        return Task.CompletedTask;
    }

    public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> mutator, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(mutator);

        lock (_sync)
        {
            if (NextUpdateException is not null)
            {
                var ex = NextUpdateException;
                NextUpdateException = null;
                throw ex;
            }

            var updated = mutator(_settings with { }) ?? throw new InvalidOperationException("Settings mutator returned null.");
            SaveCount++;
            _settings = updated with { };
            return Task.FromResult(_settings with { });
        }
    }
}
