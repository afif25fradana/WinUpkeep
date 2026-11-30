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
}
