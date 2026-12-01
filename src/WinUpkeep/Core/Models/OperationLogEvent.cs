namespace WinUpkeep.Core.Models;

using System.Globalization;

public sealed record OperationLogEvent(
    DateTime TimestampUtc,
    string PackageId,
    string Message,
    bool IsError = false)
{
    public string AccessibilityText =>
        string.Create(CultureInfo.InvariantCulture, $"{(IsError ? "Error" : "Info")} at {TimestampUtc:HH:mm:ss} for {PackageId}: {Message}");
}
