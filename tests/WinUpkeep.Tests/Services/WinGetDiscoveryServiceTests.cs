namespace WinUpkeep.Tests.Services;

using System.ComponentModel;
using System.IO;
using WinUpkeep.Core.Models;
using WinUpkeep.Core.Services;
using WinUpkeep.Tests.Fakes;

public sealed class WinGetDiscoveryServiceTests
{
    [Fact]
    public async Task DiscoverUpdatesAsync_PassesStandardAutomationFlags()
    {
        string? passedFile = null;
        IReadOnlyList<string>? passedArgs = null;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            passedFile = file;
            passedArgs = args;
            return new ProcessResult(0, "No available upgrade found.", string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync(includeUnknown: false);

        Assert.NotNull(passedFile);
        Assert.Contains("winget", passedFile);
        Assert.NotNull(passedArgs);
        Assert.Contains("upgrade", passedArgs);
        Assert.Contains("--output-locale", passedArgs);
        Assert.Contains("en-US", passedArgs);
        Assert.Contains("--accept-source-agreements", passedArgs);
        Assert.Contains("--disable-interactivity", passedArgs);
        Assert.DoesNotContain("--include-unknown", passedArgs);
        Assert.Empty(result);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenIncludeUnknownTrue_AppendsIncludeUnknownFlag()
    {
        IReadOnlyList<string>? passedArgs = null;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            passedArgs = args;
            return new ProcessResult(0, "No available upgrade found.", string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        await service.DiscoverUpdatesAsync(includeUnknown: true);

        Assert.NotNull(passedArgs);
        Assert.Contains("--include-unknown", passedArgs);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenIdIsTruncated_ResolvesFullIdViaWingetList()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio 2022    Microsoft.VisualStudi… 17.0.0  17.1.0    winget
            1 upgrade available.
            """;

        const string listOutput = """
            Name                  Id                                    Version Available Source
            -------------------------------------------------------------------------------------
            Visual Studio 2022    Microsoft.VisualStudio.2022.Community 17.0.0  17.1.0    winget
            """;

        var calls = new List<(string File, IReadOnlyList<string> Args)>();

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            calls.Add((file, args));
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                Assert.Contains("--id", args);
                Assert.Contains("Microsoft.VisualStudi", args);
                Assert.Contains("--source", args);
                Assert.Contains("winget", args);
                return new ProcessResult(0, listOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var resolved = result[0];
        Assert.Equal("Microsoft.VisualStudio.2022.Community", resolved.Id);
        Assert.Equal(PackageStatus.UpdateAvailable, resolved.Status);
        Assert.Null(resolved.ErrorMessage);
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenTruncatedIdCannotBeResolved_MarksManualUpgradeRequired()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Unresolvable App      Vendor.UnresolvableAp… 1.0.0   2.0.0     winget
            1 upgrade available.
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            // winget list returns empty or no match
            return new ProcessResult(0, "No installed package found matching input criteria.", string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var unresolved = result[0];
        Assert.Equal("Vendor.UnresolvableAp…", unresolved.Id);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, unresolved.Status);
        Assert.NotNull(unresolved.ErrorMessage);
        Assert.Contains("Unable to resolve truncated WinGet ID", unresolved.ErrorMessage);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_RespectsCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, "No available upgrade found.", string.Empty));

        var service = new WinGetDiscoveryService(fakeRunner);

        // When token is already cancelled, should throw OperationCanceledException
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DiscoverUpdatesAsync(ct: cts.Token));
    }

    [Theory]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(FileNotFoundException))]
    public async Task DiscoverUpdatesAsync_WhenBinaryNotFound_ThrowsInvalidOperationException(Type exceptionType)
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            var ex = (Exception)Activator.CreateInstance(exceptionType)!;
            throw ex;
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DiscoverUpdatesAsync());

        Assert.Contains("WinGet (winget.exe) was not found or could not be launched.", ex.Message);
        Assert.IsType(exceptionType, ex.InnerException);
    }

    [Theory]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(FileNotFoundException))]
    public async Task DiscoverUpdatesAsync_WhenBinaryNotFoundDuringTruncatedResolution_MarksManualUpgradeRequired(Type exceptionType)
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio 2022    Microsoft.VisualStudi… 17.0.0  17.1.0    winget
            1 upgrade available.
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            var ex = (Exception)Activator.CreateInstance(exceptionType)!;
            throw ex;
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var unresolved = result[0];
        Assert.Equal(PackageStatus.ManualUpgradeRequired, unresolved.Status);
        Assert.Equal("WinGet binary not available", unresolved.ErrorMessage);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenListReturnsZeroCandidates_ResolvesFullIdViaWingetShow()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudi… 1.80.0  1.81.0    winget
            1 upgrade available.
            """;

        const string showOutput = """
            Found Visual Studio Code [Microsoft.VisualStudioCode]
            Version: 1.81.0
            Publisher: Microsoft Corporation
            """;

        var calls = new List<(string File, IReadOnlyList<string> Args)>();

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            calls.Add((file, args));
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, "No installed package found matching input criteria.", string.Empty);
            }

            if (args.Contains("show"))
            {
                Assert.DoesNotContain("--id", args);
                Assert.Contains("Microsoft.VisualStudi", args);
                Assert.Contains("--source", args);
                Assert.Contains("winget", args);
                Assert.Contains("--accept-source-agreements", args);
                Assert.Contains("--disable-interactivity", args);
                Assert.Contains("--output-locale", args);
                Assert.Contains("en-US", args);
                return new ProcessResult(0, showOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var resolved = result[0];
        Assert.Equal("Microsoft.VisualStudioCode", resolved.Id);
        Assert.Equal(PackageStatus.UpdateAvailable, resolved.Status);
        Assert.Null(resolved.ErrorMessage);
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenExplicitTargetingTableFollowsNoAvailableUpgradeFound_ParsesExplicitTargetingTable()
    {
        const string stdout = """
            No available upgrade found.
            The following packages have an upgrade available, but require explicit targeting for upgrade:
            Name            Id              Version         Available      Source
            ---------------------------------------------------------------------
            Discord         Discord.Discord 1.0.9000        1.0.9001       winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, stdout, string.Empty));

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var item = result[0];
        Assert.Equal("Discord.Discord", item.Id);
        Assert.True(item.RequiresExplicitTarget);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, item.Status);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WithMultiWordLocalizedHeaders_ParsesColumnsCorrectly()
    {
        const string stdout = """
            Nom             ID                             Version installée   Disponible    Source
            ---------------------------------------------------------------------------------------
            Application     Vendor.App                     1.0.0               1.1.0         winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(0, stdout, string.Empty));

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var item = result[0];
        Assert.Equal("Vendor.App", item.Id);
        Assert.Equal("Application", item.Name);
        Assert.Equal("1.0.0", item.InstalledVersion);
        Assert.Equal("1.1.0", item.AvailableVersion);
        Assert.Equal("winget", item.SourceName);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenTruncatedPrefixMatchesMultipleCandidatesAndRemainsAmbiguous_MarksManualUpgradeRequired()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio 2022    Microsoft.VisualStudi… 17.0.0  17.1.0    winget
            1 upgrade available.
            """;

        const string listOutput = """
            Name                                 Id                                    Version Available Source
            ---------------------------------------------------------------------------------------------
            Visual Studio Community              Microsoft.VisualStudio.Community      17.2.0  17.3.0    winget
            Visual Studio Professional           Microsoft.VisualStudio.Professional   17.2.0  17.3.0    winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, listOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var unresolved = result[0];
        Assert.Equal("Microsoft.VisualStudi…", unresolved.Id);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, unresolved.Status);
        Assert.Equal("Ambiguous truncated WinGet ID", unresolved.ErrorMessage);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenMultipleCandidatesMatchPrefix_CorrelatesByNameOrVersion()
    {
        const string initialOutput = """
            Name                            Id                     Version Available Source
            -------------------------------------------------------------------------------
            Visual Studio 2022 Community    Microsoft.VisualStudi… 17.0.0  17.1.0    winget
            1 upgrade available.
            """;

        const string listOutput = """
            Name                            Id                                    Version Available Source
            -----------------------------------------------------------------------------------------------
            Visual Studio 2022 Community    Microsoft.VisualStudio.2022.Community 17.0.0  17.1.0    winget
            Visual Studio 2022 Professional Microsoft.VisualStudio.2022.Professi… 17.0.0  17.1.0    winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, listOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        Assert.Single(result);
        var resolved = result[0];
        Assert.Equal("Microsoft.VisualStudio.2022.Community", resolved.Id);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenTimedOut_ThrowsTimeoutException()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(-1, string.Empty, "Timed out", TimedOut: true));

        var service = new WinGetDiscoveryService(fakeRunner);

        await Assert.ThrowsAsync<TimeoutException>(() => service.DiscoverUpdatesAsync());
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenUnexpectedExitCode_ThrowsInvalidOperationException()
    {
        var fakeRunner = new FakeProcessRunner((file, args) =>
            new ProcessResult(2, string.Empty, "Unexpected failure"));

        var service = new WinGetDiscoveryService(fakeRunner);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DiscoverUpdatesAsync());
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenTruncatedIdResolvedViaFourColumnList_ResolvesFullId()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio 2022    Microsoft.VisualStudi… 17.0.0  17.1.0    winget
            1 upgrade available.
            """;

        const string listOutput = """
            Name                  Id                                    Version Source
            --------------------------------------------------------------------------
            Visual Studio 2022    Microsoft.VisualStudio.2022.Community 17.0.0  winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, listOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        var resolved = Assert.Single(result);
        Assert.Equal("Microsoft.VisualStudio.2022.Community", resolved.Id);
        Assert.Equal("winget", resolved.SourceName);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenShowReturnsMultipleMatchesExitCode_CorrelatesByNameOrMarksAmbiguous()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudi… 1.80.0  1.81.0    winget
            1 upgrade available.
            """;

        const string showOutput = """
            Multiple packages found matching input criteria. Please refine the input.
            Name                  Id                                    Source
            ------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudioCode            winget
            Visual Studio 2022    Microsoft.VisualStudio.2022.Community winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(-1978335212, "No installed package found matching input criteria.", string.Empty);
            }

            if (args.Contains("show"))
            {
                return new ProcessResult(-1978335210, showOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        var resolved = Assert.Single(result);
        Assert.Equal("Microsoft.VisualStudioCode", resolved.Id);
        Assert.Equal(PackageStatus.UpdateAvailable, resolved.Status);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenShowReturnsNotFoundExitCode_MarksManualUpgradeRequired()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Unknown App           Vendor.MissingAppName… 1.0.0   2.0.0     winget
            1 upgrade available.
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            return new ProcessResult(-1978335212, "No package found matching input criteria.", string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        var unresolved = Assert.Single(result);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, unresolved.Status);
        Assert.Equal("Unable to resolve truncated WinGet ID", unresolved.ErrorMessage);
    }

    [Theory]
    [InlineData("…", "winget")]
    [InlineData("bad;id…", "winget")]
    [InlineData("Valid.Prefix…", "bad;source")]
    public async Task DiscoverUpdatesAsync_WhenTruncatedPrefixOrSourceInvalid_SkipsListAndShowInvocations(string id, string sourceName)
    {
        string initialOutput = $"""
            Name       Id            Version Available Source
            -------------------------------------------------
            BadPkg     {id,-13} 1.0.0   2.0.0     {sourceName}
            1 upgrade available.
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            Assert.Fail("Should not invoke winget list or show for invalid prefix or source.");
            return new ProcessResult(1, string.Empty, string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        var unresolved = Assert.Single(result);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, unresolved.Status);
        Assert.Single(fakeRunner.Invocations);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_PassesSystemDirectoryAsWorkingDirectory()
    {
        if (string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            return;
        }

        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudi… 1.80.0  1.81.0    winget
            1 upgrade available.
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, "No installed package found matching input criteria.", string.Empty);
            }

            return new ProcessResult(0, "Found Visual Studio Code [Microsoft.VisualStudioCode]", string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        await service.DiscoverUpdatesAsync();

        Assert.Equal(3, fakeRunner.Invocations.Count);
        Assert.All(fakeRunner.Invocations, inv =>
            Assert.Equal(Environment.SystemDirectory, inv.WorkingDirectory));
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenShowReturnsInvalidId_MarksManualUpgradeRequired()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudi… 1.80.0  1.81.0    winget
            1 upgrade available.
            """;

        const string showOutput = """
            Found Visual Studio Code [Microsoft.VisualStudi;calc]
            Version: 1.81.0
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, "No installed package found matching input criteria.", string.Empty);
            }

            return new ProcessResult(0, showOutput, string.Empty);
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        var item = Assert.Single(result);
        Assert.Equal("Microsoft.VisualStudi…", item.Id);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, item.Status);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenListReturnsInvalidCandidateId_MarksManualUpgradeRequired()
    {
        const string initialOutput = """
            Name                  Id                     Version Available Source
            ---------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudi… 1.80.0  1.81.0    winget
            1 upgrade available.
            """;

        const string listOutput = """
            Name                  Id                                    Version Available Source
            -------------------------------------------------------------------------------------
            Visual Studio Code    Microsoft.VisualStudi;calc            1.80.0  1.81.0    winget
            """;

        var fakeRunner = new FakeProcessRunner((file, args) =>
        {
            if (args.Contains("upgrade"))
            {
                return new ProcessResult(0, initialOutput, string.Empty);
            }

            if (args.Contains("list"))
            {
                return new ProcessResult(0, listOutput, string.Empty);
            }

            return new ProcessResult(1, string.Empty, "Unknown command");
        });

        var service = new WinGetDiscoveryService(fakeRunner);
        var result = await service.DiscoverUpdatesAsync();

        var item = Assert.Single(result);
        Assert.Equal("Microsoft.VisualStudi…", item.Id);
        Assert.Equal(PackageStatus.ManualUpgradeRequired, item.Status);
    }

    [Fact]
    public async Task DiscoverUpdatesAsync_WhenUnexpectedExitCode_IncludesStderrOrStdoutSummaryCappedAt500Chars()
    {
        var fakeRunnerStderr = new FakeProcessRunner((file, args) =>
            new ProcessResult(2, "ignored stdout", "  Failed to open source  "));
        var exStderr = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new WinGetDiscoveryService(fakeRunnerStderr).DiscoverUpdatesAsync());
        Assert.Contains("Failed to open source", exStderr.Message);

        var fakeRunnerFallback = new FakeProcessRunner((file, args) =>
            new ProcessResult(2, "  Fallback stdout error  ", "   "));
        var exFallback = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new WinGetDiscoveryService(fakeRunnerFallback).DiscoverUpdatesAsync());
        Assert.Contains("Fallback stdout error", exFallback.Message);

        var longErr = new string('x', 600);
        var fakeRunnerLong = new FakeProcessRunner((file, args) =>
            new ProcessResult(2, string.Empty, longErr));
        var exLong = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new WinGetDiscoveryService(fakeRunnerLong).DiscoverUpdatesAsync());
        Assert.Contains(new string('x', 500) + "...", exLong.Message);
        Assert.DoesNotContain(new string('x', 501), exLong.Message);
    }
}
