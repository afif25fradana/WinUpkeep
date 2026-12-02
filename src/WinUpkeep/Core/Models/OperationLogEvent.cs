namespace WinUpkeep.Core.Models;

using System.Globalization;

public sealed record OperationLogEvent(
    DateTime TimestampUtc,
    string PackageId,
    string Message,
    bool IsError = false)
{
    public DateTime LocalTimestamp => TimestampUtc.ToLocalTime();

    public string DisplayText => FormatLine(errorTag: string.Empty);

    public string ClipboardText => FormatLine(errorTag: IsError ? "[ERROR]  " : string.Empty);

    public string AccessibilityText => string.IsNullOrWhiteSpace(PackageId)
        ? string.Create(CultureInfo.InvariantCulture, $"{(IsError ? "Error" : "Info")} at {LocalTimestamp:HH:mm:ss}: {Message}")
        : string.Create(CultureInfo.InvariantCulture, $"{(IsError ? "Error" : "Info")} at {LocalTimestamp:HH:mm:ss} for {PackageId.Trim()}: {Message}");

    private string FormatLine(string errorTag) => string.IsNullOrWhiteSpace(PackageId)
        ? string.Create(CultureInfo.InvariantCulture, $"{LocalTimestamp:HH:mm:ss}  {errorTag}{Message}")
        : string.Create(CultureInfo.InvariantCulture, $"{LocalTimestamp:HH:mm:ss}  {errorTag}{PackageId.Trim()}  {Message}");
}
