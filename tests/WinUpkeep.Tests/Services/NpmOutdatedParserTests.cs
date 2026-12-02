namespace WinUpkeep.Tests.Services;

using System.Text.Json;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;

public sealed class NpmOutdatedParserTests
{
    private const string SampleOutdatedJson = """
        {
          "@ast-grep/cli": {
            "current": "0.51.0",
            "wanted": "0.51.0",
            "latest": "0.52.0",
            "dependent": "global"
          },
          "npm": {
            "current": "10.8.0",
            "wanted": "10.8.2",
            "latest": "10.8.2",
            "dependent": "global"
          }
        }
        """;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ParseOutdatedJson_ValidJsonOnExitCode0And1_ParsesPackagesIdentically(int exitCode)
    {
        var packages = NpmOutdatedParser.ParseOutdatedJson(SampleOutdatedJson, exitCode);

        Assert.Equal(2, packages.Count);

        var astGrep = packages[0];
        Assert.Equal(PackageSource.NpmGlobal, astGrep.Source);
        Assert.Equal("@ast-grep/cli", astGrep.Id);
        Assert.Equal("@ast-grep/cli", astGrep.Name);
        Assert.Equal("0.51.0", astGrep.InstalledVersion);
        Assert.Equal("0.51.0", astGrep.WantedVersion);
        Assert.Equal("0.52.0", astGrep.AvailableVersion);
        Assert.True(astGrep.IsMajorUpdate);

        var npm = packages[1];
        Assert.Equal(PackageSource.NpmGlobal, npm.Source);
        Assert.Equal("npm", npm.Id);
        Assert.Equal("npm", npm.Name);
        Assert.Equal("10.8.0", npm.InstalledVersion);
        Assert.Equal("10.8.2", npm.WantedVersion);
        Assert.Equal("10.8.2", npm.AvailableVersion);
        Assert.False(npm.IsMajorUpdate);
    }

    [Fact]
    public void ParseOutdatedJson_MissingCurrentField_SetsInstalledVersionToUnknown()
    {
        const string json = """
            {
              "some-tool": {
                "wanted": "1.2.0",
                "latest": "1.3.0"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);

        Assert.Single(packages);
        Assert.Equal("some-tool", packages[0].Id);
        Assert.Equal("Unknown", packages[0].InstalledVersion);
        Assert.Equal("1.3.0", packages[0].AvailableVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    public void ParseOutdatedJson_EmptyPayloads_ReturnsEmptyList(string stdout)
    {
        var packages = NpmOutdatedParser.ParseOutdatedJson(stdout, 0);
        Assert.Empty(packages);
    }

    [Fact]
    public void ParseOutdatedJson_NonJsonErrorOutput_ThrowsJsonException()
    {
        const string errorOutput = "npm ERR! code ENOENT\nnpm ERR! syscall spawn git";
        Assert.ThrowsAny<JsonException>(() => NpmOutdatedParser.ParseOutdatedJson(errorOutput, 1));
    }

    [Theory]
    [InlineData("@-bad/pkg")]
    [InlineData("owner/repo")]
    [InlineData("../relative-pkg")]
    [InlineData("/absolute/pkg")]
    [InlineData("-leading-dash")]
    [InlineData("pkg with space")]
    public void ParseOutdatedJson_SecurityValidation_RejectsInvalidPackageNames(string maliciousPackageName)
    {
        string json = $$"""
            {
              "{{maliciousPackageName}}": {
                "current": "1.0.0",
                "wanted": "1.1.0",
                "latest": "1.1.0"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);
        Assert.Empty(packages);
    }

    [Theory]
    [InlineData("1.0.0; calc.exe")]
    [InlineData("1.0.0 & dir")]
    [InlineData("1.0.0 | whoami")]
    [InlineData("`rm -rf /`")]
    public void ParseOutdatedJson_SecurityValidation_RejectsInjectedVersionMetacharacters(string maliciousVersion)
    {
        string json = $$"""
            {
              "safe-package": {
                "current": "1.0.0",
                "wanted": "1.0.0",
                "latest": "{{maliciousVersion}}"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);
        Assert.Empty(packages);
    }

    [Fact]
    public void ParseOutdatedJson_UnexpectedExitCode_ThrowsInvalidOperationException()
    {
        Assert.Throws<InvalidOperationException>(() =>
            NpmOutdatedParser.ParseOutdatedJson(SampleOutdatedJson, exitCode: 127));
    }

    [Fact]
    public void ParseOutdatedJson_UnexpectedExitCodeWithStderr_IncludesTruncatedStderrInException()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            NpmOutdatedParser.ParseOutdatedJson(string.Empty, exitCode: 127, stderr: "  npm ERR! E404  "));
        Assert.Contains("npm ERR! E404", ex.Message);

        var longStderr = new string('e', 600);
        var exLong = Assert.Throws<InvalidOperationException>(() =>
            NpmOutdatedParser.ParseOutdatedJson(string.Empty, exitCode: 127, stderr: longStderr));
        Assert.Contains(new string('e', 500) + "...", exLong.Message);
        Assert.DoesNotContain(new string('e', 501), exLong.Message);
    }

    [Theory]
    [InlineData("1.0.0; calc.exe")]
    [InlineData("1.0.0 & dir")]
    [InlineData("1.0.0 | whoami")]
    [InlineData("`rm -rf /`")]
    public void ParseOutdatedJson_SecurityValidation_RejectsInjectedWantedVersionMetacharacters(string maliciousVersion)
    {
        string json = $$"""
            {
              "safe-package": {
                "current": "1.0.0",
                "wanted": "{{maliciousVersion}}",
                "latest": "1.1.0"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);
        Assert.Empty(packages);
    }

    [Theory]
    [InlineData("1.0.0; calc.exe")]
    [InlineData("1.0.0 & dir")]
    [InlineData("1.0.0 | whoami")]
    [InlineData("`rm -rf /`")]
    public void ParseOutdatedJson_SecurityValidation_RejectsInjectedCurrentVersionMetacharacters(string maliciousVersion)
    {
        string json = $$"""
            {
              "safe-package": {
                "current": "{{maliciousVersion}}",
                "wanted": "1.1.0",
                "latest": "1.1.0"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);
        Assert.Empty(packages);
    }

    [Fact]
    public void ParseOutdatedJson_MissingWantedField_FallsBackToLatestVersion()
    {
        const string json = """
            {
              "some-tool": {
                "current": "1.0.0",
                "latest": "1.3.0"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);

        var pkg = Assert.Single(packages);
        Assert.Equal("1.3.0", pkg.WantedVersion);
        Assert.Equal("1.3.0", pkg.AvailableVersion);
    }

    [Theory]
    [InlineData("lodash\n")]
    [InlineData("@scope/pkg\n")]
    public void IsValidPackageName_TrailingNewline_ReturnsFalse(string packageName)
    {
        Assert.False(NpmOutdatedParser.IsValidPackageName(packageName));
    }

    [Theory]
    [InlineData("1.0.0\n")]
    [InlineData("latest\n")]
    public void IsValidVersion_TrailingNewline_ReturnsFalse(string version)
    {
        Assert.False(NpmOutdatedParser.IsValidVersion(version));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"string\"")]
    [InlineData("123")]
    [InlineData("null")]
    public void ParseOutdatedJson_NonObjectRootJson_ReturnsEmptyList(string json)
    {
        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 0);
        Assert.Empty(packages);
    }

    [Fact]
    public void ParseOutdatedJson_NonObjectPackageEntryOrMissingOrNonStringLatest_SkipsInvalidEntries()
    {
        const string json = """
            {
              "string-entry": "1.0.0",
              "number-entry": 42,
              "array-entry": [],
              "missing-latest": {
                "current": "1.0.0",
                "wanted": "1.1.0"
              },
              "nonstring-latest": {
                "current": "1.0.0",
                "latest": 123
              },
              "valid-pkg": {
                "current": "Unknown",
                "wanted": "1.2.0",
                "latest": "1.3.0"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);

        var pkg = Assert.Single(packages);
        Assert.Equal("valid-pkg", pkg.Id);
        Assert.Equal("Unknown", pkg.InstalledVersion);
        Assert.Equal("1.2.0", pkg.WantedVersion);
        Assert.Equal("1.3.0", pkg.AvailableVersion);
    }

    [Fact]
    public void ParseOutdatedJson_SemverPrereleaseAndBuildTags_ParsesCorrectly()
    {
        const string json = """
            {
              "pre-pkg": {
                "current": "1.0.0-alpha.1",
                "wanted": "1.0.0-rc.2",
                "latest": "2.0.0+build.5"
              }
            }
            """;

        var packages = NpmOutdatedParser.ParseOutdatedJson(json, 1);

        var pkg = Assert.Single(packages);
        Assert.Equal("1.0.0-alpha.1", pkg.InstalledVersion);
        Assert.Equal("1.0.0-rc.2", pkg.WantedVersion);
        Assert.Equal("2.0.0+build.5", pkg.AvailableVersion);
    }

    [Theory]
    [InlineData("lodash", true)]
    [InlineData("@scope/pkg-name_1.0", true)]
    [InlineData("a1", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("UpperCase", false)]
    [InlineData(".leading-dot", false)]
    [InlineData("_leading-underscore", false)]
    [InlineData("@scope/", false)]
    [InlineData("@scope/pkg/extra", false)]
    public void IsValidPackageName_BoundaryCases_ValidateExpectedly(string? packageName, bool expected)
    {
        Assert.Equal(expected, NpmOutdatedParser.IsValidPackageName(packageName!));
    }

    [Theory]
    [InlineData("latest", true)]
    [InlineData("0.0.0", true)]
    [InlineData("1.2.3-alpha.1", true)]
    [InlineData("1.2.3+build.42", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("1.2", false)]
    [InlineData("v1.0.0", false)]
    [InlineData("1.2.3.4", false)]
    [InlineData("1.0.0-", false)]
    [InlineData("1.0.0+", false)]
    public void IsValidVersion_BoundaryCases_ValidateExpectedly(string? version, bool expected)
    {
        Assert.Equal(expected, NpmOutdatedParser.IsValidVersion(version!));
    }
}
