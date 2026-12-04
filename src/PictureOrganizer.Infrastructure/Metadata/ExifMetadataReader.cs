using System.IO;
using System.Linq;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using MetadataExtractor.Formats.Xmp;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;
using Directory = MetadataExtractor.Directory;

namespace PictureOrganizer.Infrastructure.Metadata;

/// <summary>
/// Reads EXIF/XMP facts with MetadataExtractor and video properties with Windows Shell (ADR 0009, ADR 0042).
/// Pure observation: the file is opened read-only and never written.
/// Capture-date precedence follows docs/architecture.md:
/// DateTimeOriginal → CreateDate → container date → shell properties → mtime.
/// </summary>
public sealed partial class ExifMetadataReader(ILogger<ExifMetadataReader> logger) : IMetadataReader
{
    public Task<ImageFacts?> ReadAsync(string filePath, CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(filePath), cancellationToken);

    private ImageFacts? Read(string filePath)
    {
        var isVideo = MediaFormats.IsVideo(Path.GetExtension(filePath));
        IReadOnlyList<Directory>? directories = null;
        try
        {
            // MetadataExtractor opens the file itself; a missing file surfaces as IOException.
            directories = ImageMetadataReader.ReadMetadata(filePath);
        }
        catch (Exception ex) when (ex is IOException or ImageProcessingException or OutOfMemoryException)
        {
            if (!isVideo)
            {
                LogUnreadable(logger, filePath, ex);
                return null;
            }
        }

        if (directories is null)
        {
            if (isVideo && OperatingSystem.IsWindows() && ShellPropertyReader.TryGetVideoProperties(filePath, out var shellDur, out var shellDate, out _, out _))
            {
                return new ImageFacts(null, null, shellDate, 1, null, null, shellDur);
            }

            return null;
        }

        var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        var subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();

        var make = ifd0?.GetDescription(ExifDirectoryBase.TagMake);
        var model = ifd0?.GetDescription(ExifDirectoryBase.TagModel);
        var dateTaken = ReadDateTaken(subIfd, ifd0, directories);
        var orientation = TryGetOrientation(ifd0);
        var (latitude, longitude) = ReadGps(directories);
        var duration = ReadDuration(directories);

        if (isVideo && OperatingSystem.IsWindows() && (duration is null || dateTaken is null))
        {
            if (ShellPropertyReader.TryGetVideoProperties(filePath, out var shellDur, out var shellDate, out _, out _))
            {
                duration ??= shellDur;
                dateTaken ??= shellDate;
            }
        }

        if (make is null && model is null && dateTaken is null
            && orientation == 1 && latitude is null && longitude is null && duration is null)
        {
            // Parsed fine but carries nothing we store; still a valid observation.
            return ImageFacts.Empty;
        }

        return new ImageFacts(make, model, dateTaken, orientation, latitude, longitude, duration);
    }

    /// <summary>EXIF times carry no time zone; they are stored UTC-labeled as-is (ADR 0009).</summary>
    private static DateTimeOffset? ReadDateTaken(
        ExifSubIfdDirectory? subIfd,
        ExifIfd0Directory? ifd0,
        IReadOnlyList<Directory> directories)
    {
        foreach (var source in new Directory?[] { subIfd, ifd0 })
        {
            if (source?.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var original) == true)
            {
                return ToUtcLabelled(original);
            }

            if (source?.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var captured) == true)
            {
                return ToUtcLabelled(captured);
            }
        }

        // XMP fallback for files whose EXIF was stripped (common with exports).
        var xmp = directories.OfType<XmpDirectory>().FirstOrDefault();
        var xmpDate = xmp?.XmpMeta?.Properties
            .FirstOrDefault(p => p.Path is "xmp:CreateDate" or "exif:DateTimeOriginal")?.Value;
        if (xmpDate is { } value
            && System.DateTimeOffset.TryParse(value, out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        // QuickTime / MP4 container date fallback
        var qtMovie = directories.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
        if (qtMovie?.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var qtDate) == true && qtDate.Year > 1904)
        {
            return ToUtcLabelled(qtDate);
        }

        return null;
    }

    private static double? ReadDuration(IReadOnlyList<Directory> directories)
    {
        var qtMovie = directories.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
        if (qtMovie != null)
        {
            if (qtMovie.TryGetInt64(QuickTimeMovieHeaderDirectory.TagDuration, out var duration)
                && qtMovie.TryGetInt32(QuickTimeMovieHeaderDirectory.TagTimeScale, out var timeScale)
                && timeScale > 0)
            {
                return (double)duration / timeScale;
            }
        }

        return null;
    }

    private static DateTimeOffset ToUtcLabelled(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static int TryGetOrientation(ExifIfd0Directory? ifd0) =>
        ifd0 is not null
        && ifd0.TryGetInt32(ExifDirectoryBase.TagOrientation, out var orientation)
        && orientation is >= 1 and <= 8
            ? orientation
            : 1;

    private static (double? Latitude, double? Longitude) ReadGps(IReadOnlyList<Directory> directories)
    {
        var gps = directories.OfType<GpsDirectory>().FirstOrDefault();
        if (gps?.GetGeoLocation() is not { } location)
        {
            return (null, null);
        }

        return (location.Latitude, location.Longitude);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug,
        Message = "No readable metadata in '{FilePath}'.")]
    private static partial void LogUnreadable(ILogger logger, string filePath, Exception exception);
}
