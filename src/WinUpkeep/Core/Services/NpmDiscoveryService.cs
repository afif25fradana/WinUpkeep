namespace WinUpkeep.Core.Services;

using System.ComponentModel;
using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed class NpmDiscoveryService : IUpdateDiscoveryService
{
    private static readonly string[] OutdatedArgs = ["outdated", "-g", "--depth=0", "--json", "--loglevel=error"];

    private readonly IProcessRunner _processRunner;
    private readonly NodeCliResolver? _nodeResolver;

    public PackageSource Source => PackageSource.NpmGlobal;

    public NpmDiscoveryService(
        IProcessRunner processRunner,
        NodeCliResolver? nodeResolver = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _nodeResolver = nodeResolver;
    }

    public async Task<IReadOnlyList<PackageItem>> DiscoverUpdatesAsync(bool includeUnknown = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var env = NodeCliResolution.CreateNpmEnvironment();
        ProcessResult? result = null;

        foreach (var (fileName, arguments) in NodeCliResolution.GetInvocations(_nodeResolver, OutdatedArgs))
        {
            try
            {
                result = await _processRunner.RunAsync(
                    fileName: fileName,
                    arguments: arguments,
                    environmentVariables: env,
                    workingDirectory: Environment.SystemDirectory,
                    timeout: TimeSpan.FromSeconds(45),
                    ct: ct).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
            {
                // Binary not found; try next fallback candidate
            }
        }

        if (result is null)
        {
            return Array.Empty<PackageItem>();
        }

        if (result.TimedOut)
        {
            throw new TimeoutException("npm outdated discovery timed out.");
        }

        return NpmOutdatedParser.ParseOutdatedJson(result.StandardOutput, result.ExitCode, result.StandardError);
    }
}
