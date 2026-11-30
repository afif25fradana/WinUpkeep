namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

public interface ISettingsRepository
{
    Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default);
    Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default);
    Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> mutator, CancellationToken ct = default);
}
