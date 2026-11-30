namespace WinUpkeep.Presentation.Converters;

using System.Globalization;
using System.Windows;
using System.Windows.Data;

/// <summary>Collapses the element when the bound bool is true, shows it when false.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is false ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Collapsed;
}
