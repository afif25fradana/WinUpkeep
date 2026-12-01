namespace WinUpkeep.Tests.Services;

using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;

public sealed class WinGetCliParserTests
{
    [Fact]
    public void ParseUpgradeOutput_StandardTable_ParsesFieldsCorrectly()
    {
        const string stdout = """
            Name                                            Id                             Version         Available     Source
            -------------------------------------------------------------------------------------------------------------------
            Antigravity CLI                                 Google.AntigravityCLI          1.5.5           1.5.13        winget
            Eclipse Temurin JDK with Hotspot 25.0.5+8 (x64) EclipseAdoptium.Temurin.25.JDK 25.0.5.8        25.0.5.102    winget
            Spotify Music                                   Spotify.Spotify                1.2.0           1.2.1         msstore
            3 upgrades available.
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Equal(3, packages.Count);

        var first = packages[0];
        Assert.Equal(PackageSource.WinGet, first.Source);
        Assert.Equal("Google.AntigravityCLI", first.Id);
        Assert.Equal("Antigravity CLI", first.Name);
        Assert.Equal("1.5.5", first.InstalledVersion);
        Assert.Equal("1.5.13", first.AvailableVersion);
        Assert.Equal("winget", first.SourceName);
        Assert.False(first.RequiresExplicitTarget);
        Assert.Equal(PackageStatus.UpdateAvailable, first.Status);

        var second = packages[1];
        Assert.Equal("EclipseAdoptium.Temurin.25.JDK", second.Id);
        Assert.Equal("Eclipse Temurin JDK with Hotspot 25.0.5+8 (x64)", second.Name);
        Assert.Equal("25.0.5.8", second.InstalledVersion);
        Assert.Equal("25.0.5.102", second.AvailableVersion);
        Assert.Equal("winget", second.SourceName);

        var third = packages[2];
        Assert.Equal("Spotify.Spotify", third.Id);
        Assert.Equal("msstore", third.SourceName);
    }

    [Fact]
    public void ParseUpgradeOutput_LeadingLessThanInVersion_CleansPrefix()
    {
        const string stdout = """
            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Ubisoft Connect Ubisoft.Connect < 175.2.0.13423 175.2.0.13423  winget
            1 upgrade available.
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Single(packages);
        Assert.Equal("Ubisoft.Connect", packages[0].Id);
        Assert.Equal("175.2.0.13423", packages[0].InstalledVersion);
        Assert.Equal("175.2.0.13423", packages[0].AvailableVersion);
    }

    [Fact]
    public void ParseUpgradeOutput_ExplicitTargetingSection_TagsPackageAsManualUpgradeRequired()
    {
        const string stdout = """
            The following packages have an upgrade available, but require explicit targeting for upgrade:
            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Discord         Discord.Discord 1.0.9000        1.0.9001       winget
            MSYS2           MSYS2.MSYS2     20230526        20240113       winget
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Equal(2, packages.Count);
        Assert.All(packages, p =>
        {
            Assert.True(p.RequiresExplicitTarget);
            Assert.Equal(PackageStatus.ManualUpgradeRequired, p.Status);
        });
        Assert.Equal("Discord.Discord", packages[0].Id);
        Assert.Equal("MSYS2.MSYS2", packages[1].Id);
    }

    [Fact]
    public void ParseUpgradeOutput_PinnedPackagesSection_ExcludesPinnedPackages()
    {
        const string stdout = """
            The following packages have pins preventing upgrade:
            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Pinned App      Pinned.App      1.0.0           2.0.0          winget

            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Allowed App     Allowed.App     1.0.0           1.1.0          winget
            1 upgrade available.
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Single(packages);
        Assert.Equal("Allowed.App", packages[0].Id);
    }

    [Fact]
    public void ParseUpgradeOutput_ShortLines_DoesNotThrowArgumentOutOfRangeException()
    {
        const string stdout = """
            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Short App       Short.App       1.0.0           1.1.0
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Single(packages);
        Assert.Equal("Short.App", packages[0].Id);
        Assert.Equal("Short App", packages[0].Name);
        Assert.Equal("1.0.0", packages[0].InstalledVersion);
        Assert.Equal("1.1.0", packages[0].AvailableVersion);
        Assert.Null(packages[0].SourceName);
    }

    [Fact]
    public void ParseUpgradeOutput_NonEnglishHeaders_GermanAndFrench_ResolvesColumns()
    {
        const string germanStdout = """
            Name            ID                             Version         Verfügbar     Quelle
            -----------------------------------------------------------------------------------
            App Eins        Vendor.App1                    1.0.0           1.1.0         winget
            1 Aktualisierung verfügbar.
            """;

        var germanPackages = WinGetCliParser.ParseUpgradeOutput(germanStdout);
        Assert.Single(germanPackages);
        Assert.Equal("Vendor.App1", germanPackages[0].Id);
        Assert.Equal("App Eins", germanPackages[0].Name);
        Assert.Equal("1.0.0", germanPackages[0].InstalledVersion);
        Assert.Equal("1.1.0", germanPackages[0].AvailableVersion);
        Assert.Equal("winget", germanPackages[0].SourceName);

        const string frenchStdout = """
            Nom             ID                             Version         Disponible    Source
            -----------------------------------------------------------------------------------
            App Un          Vendor.AppUn                   1.0.0           1.1.0         winget
            """;

        var frenchPackages = WinGetCliParser.ParseUpgradeOutput(frenchStdout);
        Assert.Single(frenchPackages);
        Assert.Equal("Vendor.AppUn", frenchPackages[0].Id);
        Assert.Equal("App Un", frenchPackages[0].Name);
    }

    [Fact]
    public void ParseUpgradeOutput_ZeroUpgrades_ReturnsEmptyList()
    {
        const string stdout = "No available upgrade found.";

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Empty(packages);
    }

    [Fact]
    public void ParseUpgradeOutput_GarbledOrEmptyOutput_ReturnsEmptyList()
    {
        Assert.Empty(WinGetCliParser.ParseUpgradeOutput(string.Empty));
        Assert.Empty(WinGetCliParser.ParseUpgradeOutput("Random error log from console\nwithout any table"));
    }

    [Fact]
    public void ParseUpgradeOutput_ExplicitTargetingAfterNoAvailableUpgradeFound_ParsesExplicitTargetingTable()
    {
        const string stdout = """
            No available upgrade found.
            The following packages have an upgrade available, but require explicit targeting for upgrade:
            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Discord         Discord.Discord 1.0.9000        1.0.9001       winget
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Single(packages);
        Assert.Equal("Discord.Discord", packages[0].Id);
        Assert.True(packages[0].RequiresExplicitTarget);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, packages[0].Status);
    }

    [Fact]
    public void ParseUpgradeOutput_MultiWordLocalizedHeaders_FrenchVersionInstallee_ParsesColumnsCorrectly()
    {
        const string frenchStdout = """
            Nom             ID                             Version installée   Disponible    Source
            ---------------------------------------------------------------------------------------
            App Un          Vendor.AppUn                   1.0.0               1.1.0         winget
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(frenchStdout);
        Assert.Single(packages);
        Assert.Equal("Vendor.AppUn", packages[0].Id);
        Assert.Equal("App Un", packages[0].Name);
        Assert.Equal("1.0.0", packages[0].InstalledVersion);
        Assert.Equal("1.1.0", packages[0].AvailableVersion);
        Assert.Equal("winget", packages[0].SourceName);
    }

    [Fact]
    public void ParseUpgradeOutput_FourColumnListTable_MapsSourceAndLeavesAvailableEmpty()
    {
        const string stdout = """
            Name               Id                         Version       Source
            --------------------------------------------------------------------
            Visual Studio Code Microsoft.VisualStudioCode 1.80.0        winget
            Git                Git.Git                    2.42.0        winget
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Equal(2, packages.Count);
        Assert.Equal("Microsoft.VisualStudioCode", packages[0].Id);
        Assert.Equal("1.80.0", packages[0].InstalledVersion);
        Assert.Equal(string.Empty, packages[0].AvailableVersion);
        Assert.Equal("winget", packages[0].SourceName);
    }

    [Fact]
    public void ParseUpgradeOutput_ThreeColumnShowTable_MapsNameIdSource()
    {
        const string stdout = """
            Multiple packages found matching input criteria. Please refine the input.
            Name               Id                                    Source
            ---------------------------------------------------------------
            Visual Studio Code Microsoft.VisualStudioCode            winget
            Visual Studio 2022 Microsoft.VisualStudio.2022.Community winget
            """;

        var packages = WinGetCliParser.ParseUpgradeOutput(stdout);

        Assert.Equal(2, packages.Count);
        Assert.Equal("Microsoft.VisualStudioCode", packages[0].Id);
        Assert.Equal("Visual Studio Code", packages[0].Name);
        Assert.Equal("winget", packages[0].SourceName);
        Assert.Equal(string.Empty, packages[0].InstalledVersion);
        Assert.Equal(string.Empty, packages[0].AvailableVersion);
    }
}
