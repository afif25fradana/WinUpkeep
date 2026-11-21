namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        string? workingDirectory = null,
        IProgress<string>? standardOutput = null,
        IProgress<string>? standardError = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default);
}
