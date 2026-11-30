namespace WinUpkeep.Presentation.ViewModels;

public sealed class MainWindowViewModel
{
    public MainWindowViewModel(
        UpdatesTabViewModel updates,
        NpxCacheTabViewModel npxCache,
        LogDrawerViewModel logDrawer)
    {
        Updates = updates ?? throw new ArgumentNullException(nameof(updates));
        NpxCache = npxCache ?? throw new ArgumentNullException(nameof(npxCache));
        LogDrawer = logDrawer ?? throw new ArgumentNullException(nameof(logDrawer));
    }

    public UpdatesTabViewModel Updates { get; }

    public NpxCacheTabViewModel NpxCache { get; }

    public LogDrawerViewModel LogDrawer { get; }
}
