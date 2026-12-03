namespace WinUpkeep.Tests.Services;

using System.ComponentModel;
using System.IO;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class WinGetExecutionServiceTests
{
    private static PackageItem CreatePackage(
        string id = "Git.Git",
        string? sourceName = "winget",
        string installedVersion = "2.40.0",
        string availableVersion = "2.42.0") =>
        new(
            Source: PackageSource.WinGet,
            Id: id,
            Name: id,
            InstalledVersion: installedVersion,
            AvailableVersion: availableVersion,
            SourceName: sourceName);

    [Fact]
    public async Task UpgradePackageAsync_StandardUpgrade_InvokesSilentFlagsWithExactAndSource()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "Success", ""));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Success, result.Status);
        Assert.Equal(0, result.ExitCode);

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(WinGetExecutionService.ResolveWinGetExe(), invocation.FileName);
        if (!string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            Assert.Equal(Environment.SystemDirectory, invocation.WorkingDirectory);
        }
        Assert.Equal(TimeSpan.FromMinutes(10), invocation.Timeout);
        Assert.Equal(new[]
        {
            "upgrade",
            "--id",
            "Git.Git",
            "--exact",
            "--silent",
            "--disable-interactivity",
            "--accept-source-agreements",
            "--accept-package-agreements",
            "--source",
            "winget"
        }, invocation.Arguments);
    }

    [Theory]
    [InlineData("winget; calc")]
    [InlineData("has space")]
    [InlineData("-leadingdash")]
    [InlineData("has/slash")]
    public async Task UpgradePackageAsync_InvalidSourceName_RejectsInvalidCharacters(string invalidSource)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage(sourceName: invalidSource);

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Empty(fakeRunner.Invocations);
    }

    [Fact]
    public async Task UpgradePackageAsync_ExitCode0x8A150114_MapsToManualUpgradeRequired()
    {
        const int wingetManualUpgradeExitCode = unchecked((int)0x8A150114); // -1978334956
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(wingetManualUpgradeExitCode, "", "Interactive prompt required"));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.ManualUpgradeRequired, result.Status);
        Assert.Equal(wingetManualUpgradeExitCode, result.ExitCode);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task UpgradePackageAsync_ExitCode0x8A15007D_MapsToUserScopeRequiredWithoutErrorLogOrScopeFlag()
    {
        const int wingetUserScopeExitCode = unchecked((int)0x8A15007D); // -1978335107
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(wingetUserScopeExitCode, "", "Installer cannot run elevated"));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage(id: "Spotify.Spotify");
        var logs = new CollectingProgress<OperationLogEvent>();

        var result = await service.UpgradePackageAsync(pkg, progress: logs);

        Assert.Equal(PackageStatus.UserScopeRequired, result.Status);
        Assert.Equal(wingetUserScopeExitCode, result.ExitCode);
        Assert.Equal("Requires non-admin run (0x8A15007D).", result.ErrorMessage);
        Assert.Contains(logs.Items, e =>
            !e.IsError &&
            e.PackageId == "Spotify.Spotify" &&
            e.Message == "WinGet package Spotify.Spotify requires standard-user execution (0x8A15007D).");

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.DoesNotContain("--scope", invocation.Arguments);
    }

    [Fact]
    public async Task UpgradePackageAsync_InteractiveTrue_PassesInteractiveFlagWithoutSilent()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg, interactive: true);

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Null(invocation.Timeout);
        Assert.Contains("--interactive", invocation.Arguments);
        Assert.DoesNotContain("--silent", invocation.Arguments);
        Assert.DoesNotContain("--accept-source-agreements", invocation.Arguments);
        Assert.DoesNotContain("--accept-package-agreements", invocation.Arguments);
    }

    [Theory]
    [InlineData("Microsoft.VisualStudioCode…")]
    [InlineData("Microsoft.VisualStudioCode...")]
    public async Task UpgradePackageAsync_TruncatedIdWithEllipsis_FailsLoudWithoutSpawningProcess(string truncatedId)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage(id: truncatedId);

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.ManualUpgradeRequired, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Empty(fakeRunner.Invocations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid id with spaces")]
    [InlineData(";injection")]
    public async Task UpgradePackageAsync_InvalidOrEmptyId_FailsLoud(string invalidId)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage(id: invalidId);

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Empty(fakeRunner.Invocations);
    }

    [Fact]
    public async Task UpgradePackageAsync_CallerCanceled_ReturnsCancelledUpgradeResult()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new OperationCanceledException());

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Cancelled, result.Status);
        Assert.Equal(-1, result.ExitCode);
    }

    [Fact]
    public async Task UpgradePackageAsync_ProcessTimeout_ReturnsFailedUpgradeResult()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(-1, "", "Timeout", TimedOut: true));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("timed out", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpgradePackageAsync_NonZeroExitCode_ReturnsFailedWithExitCodeAndMessage()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(1, "", "installer returned 1"));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("exit code 1", result.ErrorMessage);
    }

    [Fact]
    public async Task UpgradePackageAsync_LaunchFailure_ReturnsFailedUpgradeResult()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new InvalidOperationException("Failed to start process: winget"));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("Failed to launch", result.ErrorMessage);
    }

    [Fact]
    public async Task UpgradePackageAsync_StreamsOperationLogEvents()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "Line 1\nLine 2", ""));

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();
        var logs = new List<OperationLogEvent>();
        var progress = new SyncProgress<OperationLogEvent>(e => logs.Add(e));

        var result = await service.UpgradePackageAsync(pkg, progress: progress);

        Assert.Equal(PackageStatus.Success, result.Status);
        Assert.Contains(logs, l => l.Message.Contains("Line 1"));
        Assert.Contains(logs, l => l.Message.Contains("Line 2"));
    }

    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }

    [Theory]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(FileNotFoundException))]
    public async Task UpgradePackageAsync_BinaryNotFound_ReturnsFailedUpgradeResult(Type exType)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw (Exception)Activator.CreateInstance(exType)!);

        var service = new WinGetExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpgradePackageAsync_CustomNonInteractiveTimeout_PassesConfiguredTimeout()
    {
        var fakeRunner = new FakeProcessRunner((file, args) => new ProcessResult(0, "", ""));
        var customTimeout = TimeSpan.FromMinutes(2);
        var service = new WinGetExecutionService(fakeRunner, nonInteractiveTimeout: customTimeout);

        var result = await service.UpgradePackageAsync(CreatePackage(), interactive: false);

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(customTimeout, invocation.Timeout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Constructor_NonPositiveTimeout_ThrowsArgumentOutOfRangeException(int seconds)
    {
        var fakeRunner = new FakeProcessRunner((file, args) => new ProcessResult(0, "", ""));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WinGetExecutionService(fakeRunner, nonInteractiveTimeout: TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void IsValidPackageIdAndSourceName_TrailingNewline_ReturnFalse()
    {
        Assert.False(WinGetExecutionService.IsValidPackageId("Git.Git\n"));
        Assert.False(WinGetExecutionService.IsValidSourceName("winget\n"));
    }

    [Fact]
    public async Task UpgradePackageAsync_NullPackage_ThrowsArgumentNullException()
    {
        var service = new WinGetExecutionService(new FakeProcessRunner((_, _) => new ProcessResult(0, "", "")));

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.UpgradePackageAsync(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task UpgradePackageAsync_NullOrWhitespaceSourceName_OmitsSourceFlag(string? sourceName)
    {
        var fakeRunner = new FakeProcessRunner((_, _) => new ProcessResult(0, "", ""));
        var service = new WinGetExecutionService(fakeRunner);

        var result = await service.UpgradePackageAsync(CreatePackage(sourceName: sourceName));

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.DoesNotContain("--source", invocation.Arguments);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task UpgradePackageAsync_LaunchExceptionTypes_ReturnsFailedAndLogsError(Type exType)
    {
        var fakeRunner = new FakeProcessRunner((_, _) =>
            throw (Exception)Activator.CreateInstance(exType, "launch denied")!);
        var service = new WinGetExecutionService(fakeRunner);
        var logs = new CollectingProgress<OperationLogEvent>();

        var result = await service.UpgradePackageAsync(CreatePackage(), progress: logs);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("Failed to launch 'winget': launch denied", result.ErrorMessage);
        Assert.Contains(logs.Items, e => e.IsError && e.PackageId == "Git.Git" && e.Message.Contains("launch denied"));
    }

    [Fact]
    public async Task UpgradePackageAsync_StderrLines_StreamAsErrorOperationLogEvents()
    {
        var fakeRunner = new FakeProcessRunner((_, _) =>
            new ProcessResult(1, "stdout line", "stderr line 1\nstderr line 2"));
        var service = new WinGetExecutionService(fakeRunner);
        var logs = new CollectingProgress<OperationLogEvent>();

        var result = await service.UpgradePackageAsync(CreatePackage(), progress: logs);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Contains(logs.Items, e => !e.IsError && e.Message == "stdout line" && e.PackageId == "Git.Git");
        Assert.Contains(logs.Items, e => e.IsError && e.Message == "stderr line 1" && e.PackageId == "Git.Git");
        Assert.Contains(logs.Items, e => e.IsError && e.Message == "stderr line 2" && e.PackageId == "Git.Git");
    }

    [Fact]
    public void IsValidPackageId_BoundaryCases_ValidateExpectedly()
    {
        Assert.True(WinGetExecutionService.IsValidPackageId("A"));
        Assert.True(WinGetExecutionService.IsValidPackageId("App+1_2-3.pkg"));
        Assert.True(WinGetExecutionService.IsValidPackageId(new string('a', 128)));

        Assert.False(WinGetExecutionService.IsValidPackageId(null));
        Assert.False(WinGetExecutionService.IsValidPackageId(""));
        Assert.False(WinGetExecutionService.IsValidPackageId("   "));
        Assert.False(WinGetExecutionService.IsValidPackageId(new string('a', 129)));
        Assert.False(WinGetExecutionService.IsValidPackageId("-leading"));
        Assert.False(WinGetExecutionService.IsValidPackageId(".leading"));
        Assert.False(WinGetExecutionService.IsValidPackageId("Truncated…"));
        Assert.False(WinGetExecutionService.IsValidPackageId("Truncated..."));
        Assert.False(WinGetExecutionService.IsValidPackageId("bad/id"));
    }

    [Fact]
    public void IsValidSourceName_BoundaryCases_ValidateExpectedly()
    {
        Assert.True(WinGetExecutionService.IsValidSourceName("a"));
        Assert.True(WinGetExecutionService.IsValidSourceName("ms-store_1.0"));
        Assert.True(WinGetExecutionService.IsValidSourceName(new string('s', 64)));

        Assert.False(WinGetExecutionService.IsValidSourceName(null));
        Assert.False(WinGetExecutionService.IsValidSourceName(""));
        Assert.False(WinGetExecutionService.IsValidSourceName("   "));
        Assert.False(WinGetExecutionService.IsValidSourceName(new string('s', 65)));
        Assert.False(WinGetExecutionService.IsValidSourceName("-bad"));
        Assert.False(WinGetExecutionService.IsValidSourceName(".bad"));
        Assert.False(WinGetExecutionService.IsValidSourceName("bad+plus"));
        Assert.False(WinGetExecutionService.IsValidSourceName("bad space"));
    }

    [Fact]
    public void ResolveWinGetExe_ReturnsRootedPath()
    {
        var resolved = WinGetExecutionService.ResolveWinGetExe();
        Assert.True(Path.IsPathFullyQualified(resolved), $"Expected rooted path, got '{resolved}'.");
    }
}
