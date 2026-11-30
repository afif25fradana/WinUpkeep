namespace WinUpkeep.Tests.Fakes;

using System.IO;
using WinUpkeep.Core.Interfaces;
using WinUpkeep.Core.Models;

public sealed record ProcessInvocation(
    string FileName,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string>? EnvironmentVariables,
    string? WorkingDirectory,
    TimeSpan? Timeout,
    CancellationToken CancellationToken);

public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Func<string, IReadOnlyList<string>, ProcessResult> _handler;
    private readonly List<ProcessInvocation> _invocations = new();

    public IReadOnlyList<ProcessInvocation> Invocations => _invocations;

    public FakeProcessRunner(Func<string, IReadOnlyList<string>, ProcessResult> handler)
    {
        _handler = handler;
    }

    public Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        string? workingDirectory = null,
        IProgress<string>? standardOutput = null,
        IProgress<string>? standardError = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        _invocations.Add(new ProcessInvocation(
            fileName,
            arguments,
            environmentVariables,
            workingDirectory,
            timeout,
            ct));

        var result = _handler(fileName, arguments);

        if (standardOutput != null && !string.IsNullOrEmpty(result.StandardOutput))
        {
            using var reader = new StringReader(result.StandardOutput);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                standardOutput.Report(line);
            }
        }

        if (standardError != null && !string.IsNullOrEmpty(result.StandardError))
        {
            using var reader = new StringReader(result.StandardError);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                standardError.Report(line);
            }
        }

        return Task.FromResult(result);
    }
}
