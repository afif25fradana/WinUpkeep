namespace WinUpkeep.Tests.ViewModels;

using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.ViewModels;
using WinUpkeep.Tests.Fakes;
using Xunit;

public sealed class PackageItemViewModelTests
{
    [Fact]
    public void Constructor_PlainPackage_StartsSelectedAndNotDimmed()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Git.Git"));

        Assert.True(vm.IsSelected);
        Assert.False(vm.IsIgnored);
        Assert.False(vm.ShowManualBadge);
        Assert.Null(vm.WarningNotice);
    }

    [Fact]
    public void Constructor_IgnoredPackage_StartsUnchecked()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Git.Git"), isIgnored: true);

        Assert.True(vm.IsIgnored);
        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void Constructor_ExplicitTargetPackage_StartsUncheckedWithManualBadge()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Discord.Discord", requiresExplicitTarget: true));

        Assert.False(vm.IsSelected);
        Assert.True(vm.ShowManualBadge);
        Assert.NotNull(vm.WarningNotice);
        Assert.Contains("0x8A150114", vm.WarningNotice);
    }

    [Fact]
    public void IsIgnored_SetTrue_UnchecksSelection()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Git.Git"));
        Assert.True(vm.IsSelected);

        vm.IsIgnored = true;

        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void IsIgnored_SetFalse_DoesNotReselect()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Git.Git"));
        vm.IsIgnored = true;

        vm.IsIgnored = false;

        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void IsSelected_SetTrueWhileIgnored_RevertsToUnchecked()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Git.Git"), isIgnored: true);

        vm.IsSelected = true;

        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void Status_ManualUpgradeRequired_RaisesWarningNotice()
    {
        var vm = new PackageItemViewModel(TestData.WinGet("Discord.Discord"));
        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        vm.Status = PackageStatus.ManualUpgradeRequired;

        Assert.True(vm.ShowManualBadge);
        Assert.NotNull(vm.WarningNotice);
        Assert.Contains(nameof(PackageItemViewModel.WarningNotice), notified);
        Assert.Contains(nameof(PackageItemViewModel.ShowManualBadge), notified);
    }

    [Theory]
    [InlineData("1.1.0", "2.0.0", true)]
    [InlineData("1.1.0", "1.1.1", true)]
    [InlineData("2.0.0", "1.9.0", true)]
    [InlineData("1.1.0", "1.1.0", false)]
    public void IsMajorUpdate_IsTrueWheneverWantedDiffersFromLatest(string wanted, string latest, bool expected)
    {
        var vm = new PackageItemViewModel(TestData.Npm("typescript", wantedVersion: wanted, latestVersion: latest));

        Assert.Equal(expected, vm.IsMajorUpdate);
    }
}
