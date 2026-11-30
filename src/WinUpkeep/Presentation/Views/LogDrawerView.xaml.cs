namespace WinUpkeep.Presentation.Views;

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinUpkeep.Presentation.ViewModels;

public partial class LogDrawerView : UserControl
{
    private INotifyCollectionChanged? _observedEntries;

    public LogDrawerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        EntriesList.IsVisibleChanged += OnListVisibilityChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_observedEntries is not null)
        {
            _observedEntries.CollectionChanged -= OnEntriesChanged;
            _observedEntries = null;
        }

        if (e.NewValue is LogDrawerViewModel viewModel)
        {
            _observedEntries = viewModel.Entries;
            _observedEntries.CollectionChanged += OnEntriesChanged;
        }
    }

    private void OnListVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (EntriesList.IsVisible)
        {
            ScrollToLatest();
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScrollToLatest();

    private void ScrollToLatest()
    {
        // Deferred: scrolling inside CollectionChanged clamps to the pre-layout extent
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                int count = EntriesList.Items.Count;
                if (count > 0)
                {
                    EntriesList.ScrollIntoView(EntriesList.Items[count - 1]);
                }
            }),
            DispatcherPriority.Background);
    }
}
