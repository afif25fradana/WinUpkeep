using System.Collections;
using System.IO;
using System.Resources;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace WinUpkeep.Presentation.Views;

public partial class MainWindow : FluentWindow
{
    private const string TitleBarIconPackUri = "pack://application:,,,/WinUpkeep;component/Assets/winupkeep.ico";
    private const string TitleBarIconResourceKey = "assets/winupkeep.ico";
    private static readonly Lazy<IReadOnlyList<BitmapFrame>> TitleBarIconFrames = new(LoadTitleBarIconFrames);

    public MainWindow()
    {
        InitializeComponent();
        SystemThemeWatcher.Watch(this);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        UpdateTitleBarIcon(VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateTitleBarIcon(newDpi.DpiScaleX);
    }

    private void UpdateTitleBarIcon(double dpiScaleX)
    {
        TitleBarIcon.Source = SelectTitleBarIconFrame(TitleBarIconFrames.Value, dpiScaleX);
    }

    internal static BitmapFrame SelectTitleBarIconFrame(IReadOnlyList<BitmapFrame> frames, double dpiScaleX)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            throw new ArgumentException("Icon frames collection cannot be empty.", nameof(frames));
        }

        double safeScale = double.IsFinite(dpiScaleX) && dpiScaleX > 0 ? dpiScaleX : 1.0;
        double scaled = 16.0 * safeScale;
        int targetPx = scaled >= int.MaxValue ? int.MaxValue : (int)Math.Ceiling(scaled);

        BitmapFrame? bestMatch = null;
        BitmapFrame largest = frames[0];
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            if (frame.PixelWidth > largest.PixelWidth)
            {
                largest = frame;
            }

            if (frame.PixelWidth >= targetPx && (bestMatch is null || frame.PixelWidth < bestMatch.PixelWidth))
            {
                bestMatch = frame;
            }
        }

        return bestMatch ?? largest;
    }

    private static IReadOnlyList<BitmapFrame> LoadTitleBarIconFrames()
    {
        using Stream stream = OpenTitleBarIconStream();
        var decoder = new IconBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);

        var frames = new BitmapFrame[decoder.Frames.Count];
        for (int i = 0; i < decoder.Frames.Count; i++)
        {
            var frame = decoder.Frames[i];
            if (frame.CanFreeze && !frame.IsFrozen)
            {
                frame.Freeze();
            }

            frames[i] = frame;
        }

        return frames;
    }

    private static Stream OpenTitleBarIconStream()
    {
        if (Application.Current is not null)
        {
            try
            {
                var info = Application.GetResourceStream(new Uri(TitleBarIconPackUri, UriKind.Absolute));
                if (info?.Stream is not null)
                {
                    return info.Stream;
                }
            }
            catch (IOException)
            {
                // Fall back to manifest .g.resources stream when pack resource resolution fails.
            }
        }

        using var gResources = typeof(MainWindow).Assembly.GetManifestResourceStream("WinUpkeep.g.resources")
            ?? throw new InvalidOperationException("Embedded WinUpkeep.g.resources stream was not found.");
        using var reader = new ResourceReader(gResources);
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is string key &&
                string.Equals(key, TitleBarIconResourceKey, StringComparison.OrdinalIgnoreCase) &&
                entry.Value is Stream rawStream)
            {
                var copy = new MemoryStream();
                rawStream.CopyTo(copy);
                copy.Position = 0;
                return copy;
            }
        }

        throw new InvalidOperationException($"Embedded icon resource '{TitleBarIconResourceKey}' was not found.");
    }
}
