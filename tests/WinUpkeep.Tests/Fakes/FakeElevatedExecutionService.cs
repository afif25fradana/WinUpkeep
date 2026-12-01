namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class FakeElevatedExecutionService : IElevatedExecutionService
{
    public List<IReadOnlyList<PackageItem>> Batches { get; } = new();

    public int CallCount { get; private set; }

    /// <summary>Return null to simulate the worker omitting a result for a package.</summary>
    public Func<PackageItem, UpgradeResult?> Handler { get; set; } =
        _ => new UpgradeResult(PackageStatus.Success, 0);

    public Func<
        IReadOnlyList<PackageItem>,
        IProgress<OperationLogEvent>?,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>?,
        CancellationToken,
        Task<IReadOnlyDictionary<string, UpgradeResult>>>? BatchHandlerAsync { get; set; }

    public IProgress<(string PackageId, PackageStatus Status, string? Error)>? LastStatusProgress { get; private set; }

    public async Task<IReadOnlyDictionary<string, UpgradeResult>> RunWinGetBatchElevatedAsync(
        IReadOnlyList<PackageItem> packages,
        IProgress<OperationLogEvent>? progress = null,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        CallCount++;
        Batches.Add(packages);
        LastStatusProgress = statusProgress;

        if (BatchHandlerAsync is not null)
        {
            return await BatchHandlerAsync(packages, progress, statusProgress, ct).ConfigureAwait(false);
        }

        var results = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            var result = Handler(package);
            if (result is not null)
            {
                results[package.Id] = result;
            }
        }

        return results;
    }
}
