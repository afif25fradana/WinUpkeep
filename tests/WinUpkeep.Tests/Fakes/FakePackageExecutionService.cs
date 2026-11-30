namespace WinUpkeep.Tests.Fakes;

using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class FakePackageExecutionService : IPackageExecutionService
{
    private readonly Func<PackageItem, UpgradeResult> _handler;

    public FakePackageExecutionService(
        PackageSource source,
        Func<PackageItem, UpgradeResult>? handler = null)
    {
        Source = source;
        _handler = handler ?? (_ => new UpgradeResult(PackageStatus.Success, 0));
    }

    public PackageSource Source { get; }

    public List<Invocation> Invocations { get; } = new();

    public sealed record Invocation(PackageItem Package, bool Interactive);

    public Task<UpgradeResult> UpgradePackageAsync(
        PackageItem package,
        bool interactive = false,
        IProgress<OperationLogEvent>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Invocations.Add(new Invocation(package, interactive));
        return Task.FromResult(_handler(package));
    }
}
