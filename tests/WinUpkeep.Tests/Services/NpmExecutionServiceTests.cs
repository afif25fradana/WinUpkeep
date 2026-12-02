namespace WinUpkeep.Tests.Services;

using System.ComponentModel;
using System.IO;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class NpmExecutionServiceTests
{
    private static PackageItem CreatePackage(
        string id = "typescript",
        string installedVersion = "5.0.0",
        string availableVersion = "5.3.3") =>
        new(
            Source: PackageSource.NpmGlobal,
            Id: id,
            Name: id,
            InstalledVersion: installedVersion,
            AvailableVersion: availableVersion);

    [Fact]
    public async Task UpgradePackageAsync_StandardPackage_InvokesInstallWithAvailableVersion()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "added 1 package", ""));

        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var pkg = CreatePackage("typescript", "5.0.0", "5.3.3");
        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Success, result.Status);
        Assert.Equal(0, result.ExitCode);

        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal("C:\\nodejs\\node.exe", invocation.FileName);
        if (!string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            Assert.Equal(Environment.SystemDirectory, invocation.WorkingDirectory);
        }
        Assert.Equal(new[] { "C:\\nodejs\\npm-cli.js", "install", "-g", "typescript@5.3.3" }, invocation.Arguments);
        Assert.Equal(TimeSpan.FromMinutes(10), invocation.Timeout);
        Assert.NotNull(invocation.EnvironmentVariables);
        Assert.Equal("false", invocation.EnvironmentVariables["NPM_CONFIG_UPDATE_NOTIFIER"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task UpgradePackageAsync_BlankAvailableVersion_FallsBackToLatest(string? blankVersion)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "added 1 package", ""));

        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

        var pkg = CreatePackage("typescript", "5.0.0", blankVersion!);
        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(new[] { "C:\\nodejs\\npm-cli.js", "install", "-g", "typescript@latest" }, invocation.Arguments);
    }

    [Theory]
    [InlineData("pkg; calc.exe", "1.0.0")]
    [InlineData("owner/repo", "1.0.0")]
    [InlineData("-leading-dash", "1.0.0")]
    [InlineData("typescript", "1.0.0 & dir")]
    [InlineData("typescript", "1.0.0; calc")]
    public async Task UpgradePackageAsync_UnsafePackageNameOrVersion_RejectsWithoutSpawningProcess(string name, string version)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new NpmExecutionService(fakeRunner);
        var pkg = CreatePackage(name, "1.0.0", version);

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Empty(fakeRunner.Invocations);
    }

    [Fact]
    public async Task UpgradePackageAsync_DirectNodeResolved_InvokesNodeExeWithNpmCliJs()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => ("C:\\Program Files\\nodejs\\node.exe", "C:\\Program Files\\nodejs\\npm-cli.js"));

        var pkg = CreatePackage();
        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal("C:\\Program Files\\nodejs\\node.exe", invocation.FileName);
        Assert.Equal(new[] { "C:\\Program Files\\nodejs\\npm-cli.js", "install", "-g", "typescript@5.3.3" }, invocation.Arguments);
    }

    [Fact]
    public async Task UpgradePackageAsync_ShimFallback_InvokesCmdWithSafeArguments()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "", ""));

        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => (null, null));

        var pkg = CreatePackage();
        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(NodeCliResolution.ResolveCmdExe(), invocation.FileName);
        Assert.Equal(new[] { "/d", "/s", "/c", "npm install -g typescript@5.3.3" }, invocation.Arguments);
    }

    [Fact]
    public async Task UpgradePackageAsync_CallerCanceled_ReturnsCancelledUpgradeResult()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw new OperationCanceledException());

        var service = new NpmExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Cancelled, result.Status);
        Assert.Equal(-1, result.ExitCode);
    }

    [Theory]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(FileNotFoundException))]
    public async Task UpgradePackageAsync_BinaryNotFound_ReturnsFailedUpgradeResult(Type exType)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            throw (Exception)Activator.CreateInstance(exType)!);

        var service = new NpmExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpgradePackageAsync_ProcessTimeout_ReturnsFailedUpgradeResult()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(-1, "", "timeout", TimedOut: true));

        var service = new NpmExecutionService(fakeRunner);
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
            new ProcessResult(1, "", "EACCES: permission denied"));

        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => ("C:\\nodejs\\node.exe", "C:\\nodejs\\npm-cli.js"));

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
            throw new InvalidOperationException("Failed to start process"));

        var service = new NpmExecutionService(fakeRunner);
        var pkg = CreatePackage();

        var result = await service.UpgradePackageAsync(pkg);

        Assert.Equal(PackageStatus.Failed, result.Status);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("Failed to launch", result.ErrorMessage);
    }

    [Fact]
    public void OrderBatchWithSelfUpdateLast_EnsuresNpmIsIsolatedAtEnd()
    {
        var pkgNpm = CreatePackage("npm", "10.0.0", "10.2.0");
        var pkgTs = CreatePackage("typescript", "5.0.0", "5.3.3");
        var pkgEslint = CreatePackage("eslint", "8.0.0", "8.50.0");

        var ordered = NpmExecutionService.OrderBatchWithSelfUpdateLast(new[] { pkgNpm, pkgTs, pkgEslint });

        Assert.Equal(3, ordered.Count);
        Assert.Equal("typescript", ordered[0].Id);
        Assert.Equal("eslint", ordered[1].Id);
        Assert.Equal("npm", ordered[2].Id);
    }

    [Fact]
    public async Task UpgradePackageAsync_WhenNodeExeThrowsWin32Exception_FallsBackToCmdExeOnWindows()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (file == "C:\\missing\\node.exe")
            {
                throw new Win32Exception(2, "node not found");
            }

            return new ProcessResult(0, "", "");
        });

        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => ("C:\\missing\\node.exe", "C:\\missing\\npm-cli.js"));

        var result = await service.UpgradePackageAsync(CreatePackage());

        Assert.Equal(PackageStatus.Success, result.Status);
        Assert.Equal(2, fakeRunner.Invocations.Count);
        Assert.Equal("C:\\missing\\node.exe", fakeRunner.Invocations[0].FileName);
        Assert.Equal(NodeCliResolution.ResolveCmdExe(), fakeRunner.Invocations[1].FileName);
        Assert.Equal(new[] { "/d", "/s", "/c", "npm install -g typescript@5.3.3" }, fakeRunner.Invocations[1].Arguments);
    }

    [Fact]
    public async Task UpgradePackageAsync_CustomExecutionTimeout_PassesConfiguredTimeout()
    {
        var fakeRunner = new FakeProcessRunner((file, args) => new ProcessResult(0, "", ""));
        var customTimeout = TimeSpan.FromMinutes(3);
        var service = new NpmExecutionService(
            fakeRunner,
            nodeResolver: () => (null, null),
            executionTimeout: customTimeout);

        var result = await service.UpgradePackageAsync(CreatePackage());

        Assert.Equal(PackageStatus.Success, result.Status);
        var invocation = Assert.Single(fakeRunner.Invocations);
        Assert.Equal(customTimeout, invocation.Timeout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveExecutionTimeout_ThrowsArgumentOutOfRangeException(int seconds)
    {
        var fakeRunner = new FakeProcessRunner((file, args) => new ProcessResult(0, "", ""));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NpmExecutionService(fakeRunner, executionTimeout: TimeSpan.FromSeconds(seconds)));
    }
}
