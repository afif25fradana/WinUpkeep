namespace WinUpkeep.Tests.ViewModels;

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
        var infoEvent = new OperationLogEvent(timestamp, "Git.Git", "Updated cleanly");
        var errorEvent = new OperationLogEvent(timestamp, "npm", "Exit code 1", IsError: true);

        Assert.Equal("Info at 14:05:09 for Git.Git: Updated cleanly", infoEvent.AccessibilityText);
        Assert.Equal("Error at 14:05:09 for npm: Exit code 1", errorEvent.AccessibilityText);
    }
}
