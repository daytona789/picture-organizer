using System.Text.RegularExpressions;

namespace PictureOrganizer.Core.Media;

/// <summary>
/// Extracts capture timestamps embedded in media filenames (e.g., camera rolls, Google Pixel,
/// Android, iOS/macOS screen captures, WhatsApp, Signal, etc.) when EXIF metadata or JSON sidecars are missing.
/// Returns UTC <see cref="DateTimeOffset"/> if a valid timestamp is discovered; otherwise null.
/// </summary>
public static partial class FilenameDateParser
{
    private static readonly int CurrentMaxYear = DateTime.UtcNow.Year + 1;
    private const int MinYear = 1970;

    /// <summary>
    /// Attempts to parse a capture date and time from the provided filename.
    /// Directory paths and file extensions are automatically stripped prior to inspection.
    /// </summary>
    public static DateTimeOffset? TryParse(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = CleanName(fileName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        // 1. Compact date with compact time: e.g. IMG_20220815_143022, PXL_20220815_143022123, 20220815_143022
        var match = CompactDateTimeRegex().Match(name);
        if (match.Success && TryBuild(match, out var dt))
        {
            return dt;
        }

        // 2. Delimited date with delimited/spaced time: e.g. Screenshot_2022-08-15-14-30-22, 2022-08-15 14.30.22
        match = DelimitedDateTimeRegex().Match(name);
        if (match.Success && TryBuild(match, out dt))
        {
            return dt;
        }

        // 3. Underscore-separated time: e.g. WP_20220815_14_30_22_Pro
        match = UnderscoreTimeRegex().Match(name);
        if (match.Success && TryBuild(match, out dt))
        {
            return dt;
        }

        // 4. macOS / iOS Screen Shot format: e.g. Screen Shot 2022-08-15 at 14.30.22 or 2.30.22 PM
        match = AppleScreenShotRegex().Match(name);
        if (match.Success && TryBuildAppleScreenShot(match, out dt))
        {
            return dt;
        }

        // 5. WhatsApp style date: e.g. IMG-20220815-WA0001, VID-20220815-WA0002
        match = WhatsAppDateRegex().Match(name);
        if (match.Success && TryBuildDateOnly(match, out dt))
        {
            return dt;
        }

        // 6. Delimited date only: e.g. 2022-08-15, Photo_2022-08-15
        match = DelimitedDateOnlyRegex().Match(name);
        if (match.Success && TryBuildDateOnly(match, out dt))
        {
            return dt;
        }

        // 7. Compact date only bounded: e.g. Photo_20220815 or 20220815_photo
        match = CompactDateOnlyRegex().Match(name);
        if (match.Success && TryBuildDateOnly(match, out dt))
        {
            return dt;
        }

        return null;
    }

    private static string CleanName(string fileName)
    {
        var lastSlash = fileName.LastIndexOfAny(['/', '\\']);
        var name = lastSlash >= 0 ? fileName[(lastSlash + 1)..] : fileName;
        var lastDot = name.LastIndexOf('.');
        if (lastDot > 0)
        {
            name = name[..lastDot];
        }

        return name;
    }

    private static bool TryBuild(Match match, out DateTimeOffset result)
    {
        result = default;
        if (!int.TryParse(match.Groups["year"].ValueSpan, out var year) ||
            !int.TryParse(match.Groups["month"].ValueSpan, out var month) ||
            !int.TryParse(match.Groups["day"].ValueSpan, out var day) ||
            !int.TryParse(match.Groups["hour"].ValueSpan, out var hour) ||
            !int.TryParse(match.Groups["min"].ValueSpan, out var min))
        {
            return false;
        }

        var sec = 0;
        if (match.Groups["sec"].Success && int.TryParse(match.Groups["sec"].ValueSpan, out var parsedSec))
        {
            sec = parsedSec;
        }

        if (!IsValidDate(year, month, day) || !IsValidTime(hour, min, sec))
        {
            return false;
        }

        result = new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero);
        return true;
    }

    private static bool TryBuildAppleScreenShot(Match match, out DateTimeOffset result)
    {
        result = default;
        if (!int.TryParse(match.Groups["year"].ValueSpan, out var year) ||
            !int.TryParse(match.Groups["month"].ValueSpan, out var month) ||
            !int.TryParse(match.Groups["day"].ValueSpan, out var day) ||
            !int.TryParse(match.Groups["hour"].ValueSpan, out var hour) ||
            !int.TryParse(match.Groups["min"].ValueSpan, out var min))
        {
            return false;
        }

        var sec = 0;
        if (match.Groups["sec"].Success && int.TryParse(match.Groups["sec"].ValueSpan, out var parsedSec))
        {
            sec = parsedSec;
        }

        if (match.Groups["ampm"].Success)
        {
            var ampm = match.Groups["ampm"].Value;
            if (string.Equals(ampm, "PM", StringComparison.OrdinalIgnoreCase) && hour < 12)
            {
                hour += 12;
            }
            else if (string.Equals(ampm, "AM", StringComparison.OrdinalIgnoreCase) && hour == 12)
            {
                hour = 0;
            }
        }

        if (!IsValidDate(year, month, day) || !IsValidTime(hour, min, sec))
        {
            return false;
        }

        result = new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero);
        return true;
    }

    private static bool TryBuildDateOnly(Match match, out DateTimeOffset result)
    {
        result = default;
        if (!int.TryParse(match.Groups["year"].ValueSpan, out var year) ||
            !int.TryParse(match.Groups["month"].ValueSpan, out var month) ||
            !int.TryParse(match.Groups["day"].ValueSpan, out var day))
        {
            return false;
        }

        if (!IsValidDate(year, month, day))
        {
            return false;
        }

        result = new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero);
        return true;
    }

    private static bool IsValidDate(int year, int month, int day)
    {
        if (year < MinYear || year > CurrentMaxYear)
        {
            return false;
        }

        if (month < 1 || month > 12)
        {
            return false;
        }

        var daysInMonth = DateTime.DaysInMonth(year, month);
        return day >= 1 && day <= daysInMonth;
    }

    private static bool IsValidTime(int hour, int min, int sec)
    {
        return hour is >= 0 and <= 23 &&
               min is >= 0 and <= 59 &&
               sec is >= 0 and <= 59;
    }

    // 1. Compact date + compact time (e.g. 20220815_143022, IMG_20220815_143022, PXL_20220815_143022123)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)(?<month>0[1-9]|1[0-2])(?<day>0[1-9]|[12]\d|3[01])[_-](?<hour>[01]\d|2[0-3])(?<min>[0-5]\d)(?<sec>[0-5]\d)", RegexOptions.CultureInvariant)]
    private static partial Regex CompactDateTimeRegex();

    // 2. Delimited date + time (e.g. 2022-08-15-14-30-22, 2022-08-15 14.30.22, Screenshot_2022-08-15-14-30-22)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)[-_.](?<month>0[1-9]|1[0-2])[-_.](?<day>0[1-9]|[12]\d|3[01])[-_ T](?<hour>[01]\d|2[0-3])[-_.](?<min>[0-5]\d)(?:[-_.](?<sec>[0-5]\d))?", RegexOptions.CultureInvariant)]
    private static partial Regex DelimitedDateTimeRegex();

    // 3. Underscore-separated time (e.g. WP_20220815_14_30_22_Pro)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)(?<month>0[1-9]|1[0-2])(?<day>0[1-9]|[12]\d|3[01])_(?<hour>[01]\d|2[0-3])_(?<min>[0-5]\d)_(?<sec>[0-5]\d)", RegexOptions.CultureInvariant)]
    private static partial Regex UnderscoreTimeRegex();

    // 4. macOS / iOS Screen Shot format (e.g. Screen Shot 2022-08-15 at 14.30.22 or 2.30.22 PM)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)[-_.](?<month>0[1-9]|1[0-2])[-_.](?<day>0[1-9]|[12]\d|3[01])\s+at\s+(?<hour>[01]?\d)[-.:](?<min>[0-5]\d)(?:[-.:](?<sec>[0-5]\d))?\s*(?<ampm>AM|PM)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AppleScreenShotRegex();

    // 5. WhatsApp formatted date (e.g. IMG-20220815-WA0001, VID-20220815-WA0002)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)(?<month>0[1-9]|1[0-2])(?<day>0[1-9]|[12]\d|3[01])[-_]WA(?!\d)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WhatsAppDateRegex();

    // 6. Delimited date only (e.g. 2022-08-15, Photo_2022-08-15)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)[-_](?<month>0[1-9]|1[0-2])[-_](?<day>0[1-9]|[12]\d|3[01])(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DelimitedDateOnlyRegex();

    // 7. Compact date only preceded or followed by non-digits (e.g. Photo_20220815 or 20220815_photo)
    [GeneratedRegex(@"(?<!\d)(?<year>19\d\d|20\d\d)(?<month>0[1-9]|1[0-2])(?<day>0[1-9]|[12]\d|3[01])(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex CompactDateOnlyRegex();
}
