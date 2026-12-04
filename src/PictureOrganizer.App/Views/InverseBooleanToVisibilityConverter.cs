using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PictureOrganizer.App.Views;

/// <summary>true → Collapsed, false → Visible. Used for placeholder visibility on tiles.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
