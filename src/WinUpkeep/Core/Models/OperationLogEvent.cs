namespace WinUpkeep.Core.Models;

public sealed record OperationLogEvent(
    DateTime TimestampUtc,
    string PackageId,
    string Message,
    bool IsError = false);
