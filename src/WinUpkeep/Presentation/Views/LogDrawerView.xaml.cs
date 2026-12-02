namespace WinUpkeep.Presentation.Views;

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinUpkeep.Presentation.ViewModels;

public partial class LogDrawerView : UserControl
{
    private INotifyCollectionChanged? _observedEntries;
    private bool _followTail = true;
    private bool _isProgrammaticScroll;
    private bool _scrollPending;

    public LogDrawerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        EntriesList.IsVisibleChanged += OnListVisibilityChanged;
        EntriesList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollViewerScrollChanged));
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

    private void OnScrollViewerScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isProgrammaticScroll ||
            !EntriesList.IsVisible ||
            e.OriginalSource is not ScrollViewer sv ||
            !ReferenceEquals(sv.TemplatedParent, EntriesList) ||
            e.ExtentHeightChange != 0 ||
            e.ViewportHeightChange != 0 ||
            e.VerticalChange == 0)
        {
            return;
        }

        _followTail = sv.ScrollableHeight <= 0 || (sv.ScrollableHeight - sv.VerticalOffset) <= 0.5;
    }

    private void OnListVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (EntriesList.IsVisible && _followTail)
        {
            ScheduleScrollToLatest();
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _followTail = true;
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Add && EntriesList.IsVisible && _followTail)
        {
            ScheduleScrollToLatest();
        }
    }

    private void ScheduleScrollToLatest()
    {
        if (_scrollPending)
        {
            return;
        }

        _scrollPending = true;
        // Deferred: scrolling inside CollectionChanged clamps to the pre-layout extent
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                _scrollPending = false;
                if (!EntriesList.IsVisible || !_followTail || EntriesList.Items.Count == 0)
                {
                    return;
                }

                _isProgrammaticScroll = true;
                try
                {
                    EntriesList.ScrollIntoView(EntriesList.Items[^1]);
                    EntriesList.UpdateLayout();
                }
                finally
                {
                    _isProgrammaticScroll = false;
                }
            }),
            DispatcherPriority.Background);
    }
}
