namespace WinUpkeep.Presentation.Services;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

/// <summary>
/// Stand-in until the elevated worker and its named pipe ship. It reports every package as
/// cancelled with an explanation rather than pretending the batch ran, so the gap is visible
/// in the log instead of silent.
/// </summary>
public sealed class UnavailableElevatedExecutionService : IElevatedExecutionService
{
    internal const string UnavailableMessage =
        "Elevated updates are not available in this build yet. Run the update without elevation, or update the app in its own UI.";

    public Task<IReadOnlyDictionary<string, UpgradeResult>> RunWinGetBatchElevatedAsync(
        IReadOnlyList<PackageItem> packages,
        IProgress<OperationLogEvent>? progress = null,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ct.ThrowIfCancellationRequested();

        progress?.Report(new OperationLogEvent(
            DateTime.UtcNow,
            string.Empty,
            UnavailableMessage,
            IsError: true));

        var results = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            var result = new UpgradeResult(PackageStatus.Cancelled, -1, UnavailableMessage);
            results[package.Id] = result;
            statusProgress?.Report((package.Id, result.Status, result.ErrorMessage));
        }

        return Task.FromResult((IReadOnlyDictionary<string, UpgradeResult>)results);
    }
}
