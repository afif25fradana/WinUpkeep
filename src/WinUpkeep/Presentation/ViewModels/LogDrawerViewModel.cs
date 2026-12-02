namespace WinUpkeep.Presentation.ViewModels;

using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUpkeep.Core.Models;

public sealed partial class LogDrawerViewModel : ObservableObject
{
    // shortcut: oldest lines are dropped past this cap, raise it if full install logs need auditing
    internal const int MaxEntries = 5000;

    private readonly Action<string> _copyToClipboard;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopySelectedCommand))]
    private OperationLogEvent? _selectedEntry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDroppedEntries), nameof(TruncationSummary))]
    private int _droppedCount;

    public LogDrawerViewModel(Action<string>? copyToClipboard = null)
    {
        _copyToClipboard = copyToClipboard ?? DefaultCopyToClipboard;
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasEntries));
            ClearCommand.NotifyCanExecuteChanged();
            CopyCommand.NotifyCanExecuteChanged();
        };
    }

    public ObservableCollection<OperationLogEvent> Entries { get; } = new();

    public bool HasEntries => Entries.Count > 0;

    public bool HasDroppedEntries => DroppedCount > 0;

    public string TruncationSummary => DroppedCount > 0
        ? string.Create(CultureInfo.InvariantCulture, $"Showing latest {MaxEntries:N0} entries ({DroppedCount:N0} older dropped)")
        : string.Empty;

    private bool CanCopySelected => SelectedEntry is not null;

    public void Append(OperationLogEvent entry)
    {
        Entries.Add(entry);

        while (Entries.Count > MaxEntries)
        {
            Entries.RemoveAt(0);
            DroppedCount++;
        }
    }

    [RelayCommand(CanExecute = nameof(HasEntries))]
    private void Clear()
    {
        Entries.Clear();
        SelectedEntry = null;
        DroppedCount = 0;
    }

    [RelayCommand(CanExecute = nameof(HasEntries))]
    private void Copy()
    {
        if (Entries.Count == 0)
        {
            return;
        }

        TryCopyText(string.Join(Environment.NewLine, Entries.Select(static e => e.ClipboardText)));
    }

    [RelayCommand(CanExecute = nameof(CanCopySelected))]
    private void CopySelected()
    {
        if (SelectedEntry is null)
        {
            return;
        }

        TryCopyText(SelectedEntry.ClipboardText);
    }

    private void TryCopyText(string text)
    {
        try
        {
            _copyToClipboard(text);
        }
        catch (ExternalException ex)
        {
            Append(new OperationLogEvent(
                DateTime.UtcNow,
                string.Empty,
                $"Could not copy log to clipboard: {ex.Message}",
                IsError: true));
        }
    }

    private static void DefaultCopyToClipboard(string text) => Clipboard.SetText(text);
}
