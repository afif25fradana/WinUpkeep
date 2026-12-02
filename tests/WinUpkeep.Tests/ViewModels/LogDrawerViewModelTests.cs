namespace WinUpkeep.Tests.ViewModels;

using System.Globalization;
using System.Runtime.InteropServices;
using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.ViewModels;
using Xunit;

public sealed class LogDrawerViewModelTests
{
    private static OperationLogEvent Line(string message, bool isError = false) =>
        new(DateTime.UtcNow, "Git.Git", message, isError);

    [Fact]
    public void Append_AddsEntryAndRaisesHasEntries()
    {
        var vm = new LogDrawerViewModel();
        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        vm.Append(Line("installing"));

        Assert.Single(vm.Entries);
        Assert.True(vm.HasEntries);
        Assert.Contains(nameof(LogDrawerViewModel.HasEntries), notified);
    }

    [Fact]
    public void Append_BeyondCap_DropsOldestLine()
    {
        var vm = new LogDrawerViewModel();

        for (int i = 0; i <= LogDrawerViewModel.MaxEntries; i++)
        {
            vm.Append(Line($"line {i}"));
        }

        Assert.Equal(LogDrawerViewModel.MaxEntries, vm.Entries.Count);
        Assert.Equal("line 1", vm.Entries[0].Message);
        Assert.Equal($"line {LogDrawerViewModel.MaxEntries}", vm.Entries[^1].Message);
    }

    [Fact]
    public void Clear_EmptiesEntriesAndHasEntries()
    {
        var vm = new LogDrawerViewModel();
        vm.Append(Line("one"));

        vm.ClearCommand.Execute(null);

        Assert.Empty(vm.Entries);
        Assert.False(vm.HasEntries);
    }

    [Fact]
    public void ClearCommand_CanExecuteTracksHasEntriesAndRaisesCanExecuteChanged()
    {
        var vm = new LogDrawerViewModel();
        int canExecuteChangedCount = 0;
        vm.ClearCommand.CanExecuteChanged += (_, _) => canExecuteChangedCount++;

        Assert.False(vm.ClearCommand.CanExecute(null));

        vm.Append(Line("one"));
        Assert.True(vm.ClearCommand.CanExecute(null));
        Assert.True(canExecuteChangedCount >= 1);

        int countBeforeClear = canExecuteChangedCount;
        vm.ClearCommand.Execute(null);

        Assert.False(vm.ClearCommand.CanExecute(null));
        Assert.True(canExecuteChangedCount > countBeforeClear);
    }

    [Fact]
    public void OperationLogEvent_AccessibilityText_FormatsInfoAndErrorEntries()
    {
        var timestamp = new DateTime(2026, 12, 1, 14, 5, 9, DateTimeKind.Utc);
        var expectedLocal = timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var infoEvent = new OperationLogEvent(timestamp, "Git.Git", "Updated cleanly");
        var errorEvent = new OperationLogEvent(timestamp, "npm", "Exit code 1", IsError: true);
        var generalInfo = new OperationLogEvent(timestamp, string.Empty, "Scan complete");
        var generalError = new OperationLogEvent(timestamp, "   ", "Scan failed", IsError: true);

        Assert.Equal($"Info at {expectedLocal} for Git.Git: Updated cleanly", infoEvent.AccessibilityText);
        Assert.Equal($"Error at {expectedLocal} for npm: Exit code 1", errorEvent.AccessibilityText);
        Assert.Equal($"Info at {expectedLocal}: Scan complete", generalInfo.AccessibilityText);
        Assert.Equal($"Error at {expectedLocal}: Scan failed", generalError.AccessibilityText);
    }

    [Fact]
    public void OperationLogEvent_LocalTimestamp_HandlesUtcLocalAndUnspecifiedWithoutDoubleShift()
    {
        var utc = new DateTime(2026, 12, 1, 14, 5, 9, DateTimeKind.Utc);
        var local = utc.ToLocalTime();
        var unspecified = new DateTime(2026, 12, 1, 14, 5, 9, DateTimeKind.Unspecified);

        var fromUtc = new OperationLogEvent(utc, "Git.Git", "Updated");
        var fromLocal = new OperationLogEvent(local, "Git.Git", "Updated");
        var fromUnspecified = new OperationLogEvent(unspecified, "Git.Git", "Updated");

        Assert.Equal(local, fromUtc.LocalTimestamp);
        Assert.Equal(local, fromLocal.LocalTimestamp);
        Assert.Equal(local, fromUnspecified.LocalTimestamp);
        Assert.Equal(DateTimeKind.Local, fromUnspecified.LocalTimestamp.Kind);
    }

    [Fact]
    public void OperationLogEvent_DisplayTextAndClipboardText_FormatExpectedStrings()
    {
        var local = new DateTime(2026, 12, 1, 9, 8, 7, DateTimeKind.Local);
        var infoWithPkg = new OperationLogEvent(local, " Git.Git ", "Updated cleanly");
        var infoNoPkg = new OperationLogEvent(local, "  ", "Scan complete");
        var errorWithPkg = new OperationLogEvent(local, "npm", "Exit code 1", IsError: true);
        var errorNoPkg = new OperationLogEvent(local, string.Empty, "Clipboard error", IsError: true);

        Assert.Equal("09:08:07  Git.Git  Updated cleanly", infoWithPkg.DisplayText);
        Assert.Equal("09:08:07  Scan complete", infoNoPkg.DisplayText);
        Assert.Equal("09:08:07  Git.Git  Updated cleanly", infoWithPkg.ClipboardText);
        Assert.Equal("09:08:07  Scan complete", infoNoPkg.ClipboardText);
        Assert.Equal("09:08:07  [ERROR]  npm  Exit code 1", errorWithPkg.ClipboardText);
        Assert.Equal("09:08:07  [ERROR]  Clipboard error", errorNoPkg.ClipboardText);
    }

    [Fact]
    public void Append_BeyondCap_TracksDroppedCountAndTruncationSummary()
    {
        var vm = new LogDrawerViewModel();
        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        Assert.Equal(0, vm.DroppedCount);
        Assert.False(vm.HasDroppedEntries);
        Assert.Equal(string.Empty, vm.TruncationSummary);

        for (int i = 0; i <= LogDrawerViewModel.MaxEntries + 1; i++)
        {
            vm.Append(Line($"line {i}"));
        }

        Assert.Equal(2, vm.DroppedCount);
        Assert.True(vm.HasDroppedEntries);
        Assert.Equal("Showing latest 5,000 entries (2 older dropped)", vm.TruncationSummary);
        Assert.Contains(nameof(LogDrawerViewModel.DroppedCount), notified);
        Assert.Contains(nameof(LogDrawerViewModel.HasDroppedEntries), notified);
        Assert.Contains(nameof(LogDrawerViewModel.TruncationSummary), notified);
    }

    [Fact]
    public void Clear_ResetsEntriesSelectedEntryAndDroppedCount()
    {
        var vm = new LogDrawerViewModel(_ => { });
        for (int i = 0; i <= LogDrawerViewModel.MaxEntries; i++)
        {
            vm.Append(Line($"line {i}"));
        }

        vm.SelectedEntry = vm.Entries[0];
        Assert.True(vm.CopyCommand.CanExecute(null));
        Assert.True(vm.CopySelectedCommand.CanExecute(null));

        vm.ClearCommand.Execute(null);

        Assert.Empty(vm.Entries);
        Assert.False(vm.HasEntries);
        Assert.Null(vm.SelectedEntry);
        Assert.Equal(0, vm.DroppedCount);
        Assert.False(vm.HasDroppedEntries);
        Assert.Equal(string.Empty, vm.TruncationSummary);
        Assert.False(vm.CopyCommand.CanExecute(null));
        Assert.False(vm.CopySelectedCommand.CanExecute(null));
    }

    [Fact]
    public void CopyCommand_CopiesAllEntriesInOrderAndTracksCanExecute()
    {
        string? copied = null;
        var vm = new LogDrawerViewModel(text => copied = text);
        int canExecuteChangedCount = 0;
        vm.CopyCommand.CanExecuteChanged += (_, _) => canExecuteChangedCount++;

        Assert.False(vm.CopyCommand.CanExecute(null));

        var local = new DateTime(2026, 12, 1, 10, 11, 12, DateTimeKind.Local);
        var first = new OperationLogEvent(local, "Git.Git", "Started");
        var second = new OperationLogEvent(local, "npm", "Failed", IsError: true);
        vm.Append(first);
        vm.Append(second);

        Assert.True(vm.CopyCommand.CanExecute(null));
        Assert.True(canExecuteChangedCount >= 1);

        vm.CopyCommand.Execute(null);

        Assert.Equal(
            string.Join(Environment.NewLine, first.ClipboardText, second.ClipboardText),
            copied);
    }

    [Fact]
    public void CopySelectedCommand_CopiesSelectedEntryOnlyWhenSelected()
    {
        string? copied = null;
        var vm = new LogDrawerViewModel(text => copied = text);
        var local = new DateTime(2026, 12, 1, 10, 11, 12, DateTimeKind.Local);
        var first = new OperationLogEvent(local, "Git.Git", "Started");
        var second = new OperationLogEvent(local, "npm", "Failed", IsError: true);
        vm.Append(first);
        vm.Append(second);

        Assert.False(vm.CopySelectedCommand.CanExecute(null));

        vm.SelectedEntry = second;
        Assert.True(vm.CopySelectedCommand.CanExecute(null));

        vm.CopySelectedCommand.Execute(null);
        Assert.Equal(second.ClipboardText, copied);

        vm.SelectedEntry = null;
        Assert.False(vm.CopySelectedCommand.CanExecute(null));
    }

    [Fact]
    public void CopyCommands_WhenClipboardThrowsExternalException_AppendsErrorEntryWithoutThrowing()
    {
        var vm = new LogDrawerViewModel(_ => throw new ExternalException("Clipboard busy"));
        var entry = Line("one");
        vm.Append(entry);
        vm.SelectedEntry = entry;

        vm.CopyCommand.Execute(null);
        Assert.Equal(2, vm.Entries.Count);
        Assert.True(vm.Entries[^1].IsError);
        Assert.Equal("Could not copy log to clipboard: Clipboard busy", vm.Entries[^1].Message);

        vm.CopySelectedCommand.Execute(null);
        Assert.Equal(3, vm.Entries.Count);
        Assert.True(vm.Entries[^1].IsError);
        Assert.Equal("Could not copy log to clipboard: Clipboard busy", vm.Entries[^1].Message);
    }
}
