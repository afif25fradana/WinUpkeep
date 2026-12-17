namespace WinUpkeep.Core.Interfaces;

using WinUpkeep.Core.Models;

internal sealed class ActionProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}

internal static class ActionProgress
{
    public static (IProgress<string>? StdOut, IProgress<string>? StdErr) ForOperationLog(
        IProgress<OperationLogEvent>? progress,
        string packageId) =>
        progress is null
            ? (null, null)
            : (new ActionProgress<string>(line => progress.Report(new OperationLogEvent(DateTime.UtcNow, packageId, line))),
               new ActionProgress<string>(line => progress.Report(new OperationLogEvent(DateTime.UtcNow, packageId, line, IsError: true))));
}
