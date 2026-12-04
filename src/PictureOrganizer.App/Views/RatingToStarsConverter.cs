using System.Globalization;
using System.Windows.Data;

namespace PictureOrganizer.App.Views;

/// <summary>
/// Renders a 1–5 star rating as filled/hollow glyphs; null renders as "Not rated".
/// </summary>
public sealed class RatingToStarsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not int rating || rating is < 1 or > 5)
        {
            return "Not rated";
        }

        return new string('★', rating) + new string('☆', 5 - rating);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
