namespace WinUpkeep.Tests.Fakes;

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

        return Task.FromResult(_handler(fileName, arguments));
    }
}
