namespace WinUpkeep.Presentation.ViewModels;

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUpkeep.Core.Models;

public sealed partial class LogDrawerViewModel : ObservableObject
{
    // shortcut: oldest lines are dropped past this cap, raise it if full install logs need auditing
    internal const int MaxEntries = 5000;

    [ObservableProperty]
    private bool _isExpanded;

    public LogDrawerViewModel()
    {
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasEntries));
            ClearCommand.NotifyCanExecuteChanged();
        };
    }

    public ObservableCollection<OperationLogEvent> Entries { get; } = new();

    public bool HasEntries => Entries.Count > 0;

    public void Append(OperationLogEvent entry)
    {
        Entries.Add(entry);

        while (Entries.Count > MaxEntries)
        {
            Entries.RemoveAt(0);
        }
    }

    [RelayCommand(CanExecute = nameof(HasEntries))]
    private void Clear() => Entries.Clear();
}
