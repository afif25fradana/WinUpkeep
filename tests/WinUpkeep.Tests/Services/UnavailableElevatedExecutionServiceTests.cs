namespace WinUpkeep.Tests.Services;

using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.Services;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class UnavailableElevatedExecutionServiceTests
{
    [Fact]
    public async Task RunWinGetBatchElevatedAsync_ReturnsCancelledForEveryPackageAndLogsOnce()
    {
        var service = new UnavailableElevatedExecutionService();
        var log = new CollectingProgress<OperationLogEvent>();
        var packages = new[] { TestData.WinGet("Git.Git"), TestData.WinGet("Discord.Discord") };

        var results = await service.RunWinGetBatchElevatedAsync(packages, log);

        Assert.Equal(2, results.Count);
        Assert.All(results.Values, r =>
        {
            Assert.Equal(PackageStatus.Cancelled, r.Status);
            Assert.Equal(-1, r.ExitCode);
            Assert.Contains("not available in this build", r.ErrorMessage);
        });

        var entry = Assert.Single(log.Items);
        Assert.True(entry.IsError);
        Assert.Contains("not available in this build", entry.Message);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_ReportsPerPackageStatusProgress()
    {
        var service = new UnavailableElevatedExecutionService();
        var statuses = new CollectingProgress<(string PackageId, PackageStatus Status, string? Error)>();

        await service.RunWinGetBatchElevatedAsync(new[] { TestData.WinGet("Git.Git") }, null, statuses);

        var update = Assert.Single(statuses.Items);
        Assert.Equal("Git.Git", update.PackageId);
        Assert.Equal(PackageStatus.Cancelled, update.Status);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_EmptyBatch_ReturnsEmptyAndStillExplainsWhy()
    {
        var service = new UnavailableElevatedExecutionService();
        var log = new CollectingProgress<OperationLogEvent>();

        var results = await service.RunWinGetBatchElevatedAsync(Array.Empty<PackageItem>(), log);

        Assert.Empty(results);
        Assert.Single(log.Items);
    }

    [Fact]
    public async Task RunWinGetBatchElevatedAsync_PreCancelledToken_ThrowsInsteadOfReportingCancelledRows()
    {
        var service = new UnavailableElevatedExecutionService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunWinGetBatchElevatedAsync(new[] { TestData.WinGet("Git.Git") }, null, null, cts.Token));
    }
}
