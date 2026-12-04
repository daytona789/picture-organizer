using System.Globalization;
using System.Windows.Data;
using PictureOrganizer.App.Services;

namespace PictureOrganizer.App.Views;

/// <summary>
/// Converts an absolute file path into a fully loaded, frozen BitmapImage backed by the
/// high-performance two-tier BitmapLruCache (ADR 0041). The UI thread never re-decodes
/// previously viewed textures, and memory is bounded under rapid scrolling.
/// </summary>
public sealed class ImagePathToBitmapConverter : IValueConverter
{
    private readonly BitmapLruCache _cache;

    public ImagePathToBitmapConverter() : this(BitmapLruCache.Default)
    {
    }

    public ImagePathToBitmapConverter(BitmapLruCache cache)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    public int DecodePixelWidth { get; set; }

    public int DecodePixelHeight { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || path.Length == 0)
        {
            return null;
        }

        var width = DecodePixelWidth;
        var height = DecodePixelHeight;

        if (parameter is string paramStr && int.TryParse(paramStr, out var customSize))
        {
            width = customSize;
        }

        return _cache.GetOrLoad(path, width, height);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
