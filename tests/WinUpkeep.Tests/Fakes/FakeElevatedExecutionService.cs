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

    public Task<IReadOnlyDictionary<string, UpgradeResult>> RunWinGetBatchElevatedAsync(
        IReadOnlyList<PackageItem> packages,
        IProgress<OperationLogEvent>? progress = null,
        IProgress<(string PackageId, PackageStatus Status, string? Error)>? statusProgress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        CallCount++;
        Batches.Add(packages);

        var results = new Dictionary<string, UpgradeResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            var result = Handler(package);
            if (result is not null)
            {
                results[package.Id] = result;
            }
        }

        return Task.FromResult((IReadOnlyDictionary<string, UpgradeResult>)results);
    }
}
