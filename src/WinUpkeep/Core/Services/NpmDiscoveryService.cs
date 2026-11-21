namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class NpmDiscoveryService : IUpdateDiscoveryService
{
    private readonly IProcessRunner _processRunner;

    public PackageSource Source => PackageSource.NpmGlobal;

    public NpmDiscoveryService(IProcessRunner processRunner)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public async Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var args = new[] { "outdated", "-g", "--depth=0", "--json", "--loglevel=error" };
        var env = new Dictionary<string, string> { ["NPM_CONFIG_UPDATE_NOTIFIER"] = "false" };

        var binaries = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new[] { "npm", "npm.cmd" }
            : new[] { "npm" };

        ProcessResult? result = null;

        foreach (var binary in binaries)
        {
            try
            {
                result = await _processRunner.RunAsync(
                    fileName: binary,
                    arguments: args,
                    environmentVariables: env,
                    timeout: TimeSpan.FromSeconds(45),
                    ct: ct);
                break;
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
            {
                // Binary not found at this name; try next fallback candidate
            }
        }

        if (result is null)
        {
            return Array.Empty<PackageItem>();
        }

        return NpmOutdatedParser.ParseOutdatedJson(result.StandardOutput, result.ExitCode);
    }
}
