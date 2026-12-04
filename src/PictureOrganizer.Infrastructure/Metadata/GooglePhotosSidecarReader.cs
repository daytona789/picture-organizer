using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Metadata;

/// <summary>
/// Locates and reads Google Photos Takeout sidecar files and album metadata without altering source files.
/// </summary>
public sealed partial class GooglePhotosSidecarReader(ILogger<GooglePhotosSidecarReader> logger) : IGooglePhotosSidecarReader
{
    [GeneratedRegex(@"^(.+?)\((\d+)\)(\.[^.]+)$")]
    private static partial Regex NumberedDuplicateRegex();

    public string? TryFindSidecarPath(string mediaFilePath)
    {
        if (string.IsNullOrWhiteSpace(mediaFilePath))
        {
            return null;
        }

        var dir = Path.GetDirectoryName(mediaFilePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return null;
        }

        var filename = Path.GetFileName(mediaFilePath);
        var nameWithoutExt = Path.GetFileNameWithoutExtension(mediaFilePath);
        var ext = Path.GetExtension(mediaFilePath);

        // 1. Primary: <filename>.supplemental-metadata.json
        var candidate1 = Path.Combine(dir, filename + ".supplemental-metadata.json");
        if (File.Exists(candidate1))
        {
            return candidate1;
        }

        // 2. Secondary: <filename>.json (e.g. DSC03024.JPG.json)
        var candidate2 = Path.Combine(dir, filename + ".json");
        if (File.Exists(candidate2))
        {
            return candidate2;
        }

        // 3. Variant: <nameWithoutExt>.json (e.g. DSC03024.json)
        var candidate3 = Path.Combine(dir, nameWithoutExt + ".json");
        if (File.Exists(candidate3))
        {
            return candidate3;
        }

        // 4. Numbered duplicate: photo(1).jpg -> photo.jpg(1).json or photo(1).jpg.supplemental-metadata.json
        var match = NumberedDuplicateRegex().Match(filename);
        if (match.Success)
        {
            var baseName = match.Groups[1].Value;
            var num = match.Groups[2].Value;
            var originalExt = match.Groups[3].Value;

            // photo.jpg(1).json
            var dupCandidate1 = Path.Combine(dir, $"{baseName}{originalExt}({num}).json");
            if (File.Exists(dupCandidate1))
            {
                return dupCandidate1;
            }

            // photo.jpg(1).supplemental-metadata.json
            var dupCandidate2 = Path.Combine(dir, $"{baseName}{originalExt}({num}).supplemental-metadata.json");
            if (File.Exists(dupCandidate2))
            {
                return dupCandidate2;
            }

            // photo(1).json
            var dupCandidate3 = Path.Combine(dir, $"{baseName}({num}).json");
            if (File.Exists(dupCandidate3))
            {
                return dupCandidate3;
            }
        }

        // 5. Truncated filenames: Google Takeout truncates names at ~47-51 characters before appending .json
        if (filename.Length > 40)
        {
            var prefix = filename[..Math.Min(40, filename.Length)];
            try
            {
                foreach (var matchFile in Directory.EnumerateFiles(dir, prefix + "*.json"))
                {
                    // Confirm it's not a generic file
                    var matchName = Path.GetFileName(matchFile);
                    if (matchName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return matchFile;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Failed to enumerate truncated sidecars in {Directory}", dir);
            }
        }

        return null;
    }

    public GooglePhotosMediaMetadata? ReadSidecar(string sidecarPath)
    {
        if (string.IsNullOrWhiteSpace(sidecarPath) || !File.Exists(sidecarPath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(sidecarPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            string? title = root.TryGetProperty("title", out var titleProp) ? titleProp.GetString() : null;
            string? description = root.TryGetProperty("description", out var descProp) ? descProp.GetString() : null;

            DateTimeOffset? photoTakenTime = null;
            if (root.TryGetProperty("photoTakenTime", out var ptt))
            {
                photoTakenTime = ParseTimestamp(ptt);
            }

            double? latitude = null;
            double? longitude = null;
            double? altitude = null;
            if (root.TryGetProperty("geoData", out var geo))
            {
                if (geo.TryGetProperty("latitude", out var latProp) && latProp.TryGetDouble(out var lat) && Math.Abs(lat) > 0.000001)
                {
                    latitude = lat;
                }
                if (geo.TryGetProperty("longitude", out var lonProp) && lonProp.TryGetDouble(out var lon) && Math.Abs(lon) > 0.000001)
                {
                    longitude = lon;
                }
                if (geo.TryGetProperty("altitude", out var altProp) && altProp.TryGetDouble(out var alt) && Math.Abs(alt) > 0.000001)
                {
                    altitude = alt;
                }
            }

            bool isFavorite = false;
            if (root.TryGetProperty("favorited", out var favProp))
            {
                isFavorite = favProp.ValueKind == JsonValueKind.True;
            }

            List<string> people = [];
            if (root.TryGetProperty("people", out var peopleProp) && peopleProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var person in peopleProp.EnumerateArray())
                {
                    if (person.TryGetProperty("name", out var nameProp))
                    {
                        var name = nameProp.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(name))
                        {
                            people.Add(name);
                        }
                    }
                }
            }

            return new GooglePhotosMediaMetadata(
                Title: title,
                Description: description,
                PhotoTakenTimeUtc: photoTakenTime,
                GpsLatitude: latitude,
                GpsLongitude: longitude,
                GpsAltitude: altitude,
                IsFavorite: isFavorite,
                People: people);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            logger.LogDebug(ex, "Could not parse Google Photos sidecar file {Path}", sidecarPath);
            return null;
        }
    }

    public GooglePhotosAlbumMetadata? ReadAlbumMetadata(string albumDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(albumDirectoryPath) || !Directory.Exists(albumDirectoryPath))
        {
            return null;
        }

        var dirName = Path.GetFileName(albumDirectoryPath);
        if (string.IsNullOrEmpty(dirName))
        {
            return null;
        }

        // Chronological or system takeout folders are not user albums
        if (dirName.StartsWith("Photos from ", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "Trash", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "Archive", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var metadataPath = Path.Combine(albumDirectoryPath, "metadata.json");
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(metadataPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            string title = dirName;
            if (root.TryGetProperty("title", out var titleProp))
            {
                var parsedTitle = titleProp.GetString()?.Trim();
                if (!string.IsNullOrEmpty(parsedTitle))
                {
                    title = parsedTitle;
                }
            }

            string? description = root.TryGetProperty("description", out var descProp) ? descProp.GetString() : null;

            DateTimeOffset? date = null;
            if (root.TryGetProperty("date", out var dateProp))
            {
                date = ParseTimestamp(dateProp);
            }

            return new GooglePhotosAlbumMetadata(title, description, date);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            logger.LogDebug(ex, "Could not parse album metadata.json in {Path}", albumDirectoryPath);
            return null;
        }
    }

    private static DateTimeOffset? ParseTimestamp(JsonElement element)
    {
        if (element.TryGetProperty("timestamp", out var tsProp))
        {
            if (tsProp.ValueKind == JsonValueKind.String && long.TryParse(tsProp.GetString(), out var tsLong))
            {
                return DateTimeOffset.FromUnixTimeSeconds(tsLong);
            }
            if (tsProp.ValueKind == JsonValueKind.Number && tsProp.TryGetInt64(out var tsNum))
            {
                return DateTimeOffset.FromUnixTimeSeconds(tsNum);
            }
        }
        return null;
    }

    /// <summary>
    /// Checks if a given directory path contains Google Photos Takeout structures.
    /// </summary>
    public static bool IsTakeoutDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        try
        {
            if (File.Exists(Path.Combine(path, "metadata.json")))
            {
                return true;
            }

            foreach (var _ in Directory.EnumerateFiles(path, "*.supplemental-metadata.json"))
            {
                return true;
            }

            foreach (var subDir in Directory.EnumerateDirectories(path))
            {
                var dirName = Path.GetFileName(subDir);
                if (dirName.StartsWith("Photos from ", StringComparison.OrdinalIgnoreCase)
                    || File.Exists(Path.Combine(subDir, "metadata.json")))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignored on filesystem access errors.
        }

        return false;
    }
}
