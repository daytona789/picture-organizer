using System.Data.Common;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Clustering;

/// <summary>
/// Discovers and synthesizes intelligent album suggestions:
/// Trips & Outings (temporal/GPS/AI clusters), People Highlights, Best of Year, and Seasonal Highlights.
/// </summary>
public sealed class AlbumSuggestionService(
    SqliteCatalogDatabase database,
    IEventClusterer clusterer) : IAlbumSuggestionService
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly IEventClusterer _clusterer = clusterer ?? throw new ArgumentNullException(nameof(clusterer));

    public async Task<IReadOnlyList<EventCluster>> GenerateSuggestionsAsync(
        long? libraryId = null,
        TimeSpan? maxGap = null,
        int minPhotosPerEvent = 5,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();

        // 1. Query present media items with metadata & grid thumbnails
        var items = await LoadClusteringItemsAsync(connection, libraryId, cancellationToken);
        if (items.Count == 0)
        {
            return [];
        }

        // 2. Load Vision tags in batch
        var visionTags = await LoadVisionTagsAsync(connection, cancellationToken);

        // 3. Load Person names in batch
        var personMap = await LoadPersonMapAsync(connection, cancellationToken);

        // 4. Enrich clustering items
        var enrichedItems = new List<AlbumClusteringItem>(items.Count);
        foreach (var (item, dateTaken, lat, lon, thumbRel) in items)
        {
            visionTags.TryGetValue(item.Id, out var tags);
            List<string>? peopleNames = null;
            if (personMap.TryGetValue(item.Id, out var people))
            {
                peopleNames = people.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }

            enrichedItems.Add(new AlbumClusteringItem(
                Item: item,
                DateTakenUtc: dateTaken,
                GpsLatitude: lat,
                GpsLongitude: lon,
                VisionTags: tags,
                PeopleNames: peopleNames,
                ThumbnailRelativePath: thumbRel));
        }

        var results = new List<EventCluster>();

        // 5. Generate Trips & Outings via multi-dimensional clustering
        var temporalClusters = _clusterer.ClusterEnriched(enrichedItems, maxGap, minPhotosPerEvent);
        results.AddRange(temporalClusters);

        // 6. Generate "Best of [Year]" smart collections (rating >= 4 or favorite)
        var highRatedItems = enrichedItems
            .Where(i => i.Item.IsFavorite || (i.Item.Rating ?? 0) >= 4)
            .ToList();

        var byYear = highRatedItems
            .GroupBy(i => i.EffectiveTimestampUtc.Year)
            .OrderByDescending(g => g.Key);

        foreach (var yearGroup in byYear)
        {
            var yearPhotos = yearGroup.ToList();
            if (yearPhotos.Count >= Math.Min(minPhotosPerEvent, 5))
            {
                var year = yearGroup.Key;
                var cover = yearPhotos.FirstOrDefault(i => i.Item.IsFavorite)
                    ?? yearPhotos.OrderByDescending(i => i.Item.Rating ?? 0).FirstOrDefault()
                    ?? yearPhotos[0];

                var startOfYear = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
                var endOfYear = new DateTimeOffset(year, 12, 31, 23, 59, 59, TimeSpan.Zero);

                results.Add(new EventCluster(
                    SuggestedTitle: $"Best of {year}",
                    StartDateUtc: startOfYear,
                    EndDateUtc: endOfYear,
                    PhotoCount: yearPhotos.Count,
                    MediaItemIds: yearPhotos.Select(p => p.Item.Id).ToList(),
                    CoverMediaItemId: cover.Item.Id,
                    CoverThumbnailRelativePath: cover.ThumbnailRelativePath,
                    Category: "Best Of",
                    Subtitle: $"{yearPhotos.Count} favorites & top-rated photos",
                    SmartCriteria: new SmartAlbumCriteria
                    {
                        MinRating = 4,
                        FromDateUtc = startOfYear,
                        ToDateUtc = endOfYear
                    }));
            }
        }

        // 7. Generate "Photos with [Person]" suggestions
        var personPhotoMap = new Dictionary<long, (string Name, List<AlbumClusteringItem> Photos)>();
        foreach (var item in enrichedItems)
        {
            if (personMap.TryGetValue(item.Item.Id, out var people))
            {
                foreach (var (personId, personName) in people)
                {
                    if (!personPhotoMap.TryGetValue(personId, out var entry))
                    {
                        entry = (personName, []);
                        personPhotoMap[personId] = entry;
                    }

                    entry.Photos.Add(item);
                }
            }
        }

        foreach (var (personId, (personName, personPhotos)) in personPhotoMap.OrderByDescending(kv => kv.Value.Photos.Count))
        {
            if (personPhotos.Count >= Math.Min(minPhotosPerEvent, 5))
            {
                var cover = personPhotos.FirstOrDefault(i => i.Item.IsFavorite)
                    ?? personPhotos.OrderByDescending(i => i.Item.Rating ?? 0).FirstOrDefault(i => (i.Item.Rating ?? 0) >= 4)
                    ?? personPhotos[personPhotos.Count / 2];

                var minDate = personPhotos.Min(p => p.EffectiveTimestampUtc);
                var maxDate = personPhotos.Max(p => p.EffectiveTimestampUtc);

                results.Add(new EventCluster(
                    SuggestedTitle: $"Photos with {personName}",
                    StartDateUtc: minDate,
                    EndDateUtc: maxDate,
                    PhotoCount: personPhotos.Count,
                    MediaItemIds: personPhotos.Select(p => p.Item.Id).ToList(),
                    CoverMediaItemId: cover.Item.Id,
                    CoverThumbnailRelativePath: cover.ThumbnailRelativePath,
                    Category: "People",
                    Subtitle: $"{personPhotos.Count} photos featuring {personName}",
                    SmartCriteria: new SmartAlbumCriteria
                    {
                        PersonId = personId,
                        PersonName = personName
                    }));
            }
        }

        return results;
    }

    private static async Task<List<(MediaItem Item, DateTimeOffset? DateTaken, double? Lat, double? Lon, string? ThumbRel)>> LoadClusteringItemsAsync(
        SqliteConnection connection,
        long? libraryId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        var filterSql = libraryId.HasValue ? "AND m.library_id = $libraryId" : string.Empty;
        command.CommandText = $"""
            SELECT m.id, m.library_id, m.normalized_path, m.display_path, m.directory_path,
                   m.file_name, m.extension, m.file_size_bytes, m.last_write_time_utc, m.date_added_utc,
                   m.status, m.favorite, m.rating,
                   mm.date_taken_utc, mm.gps_latitude, mm.gps_longitude,
                   grid.relative_path
            FROM media_item m
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
            WHERE m.status = 'Present' {filterSql}
            ORDER BY m.id;
            """;

        if (libraryId.HasValue)
        {
            command.Parameters.AddWithValue("$libraryId", libraryId.Value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var list = new List<(MediaItem, DateTimeOffset?, double?, double?, string?)>();

        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            var libId = reader.GetInt64(1);
            var normPath = reader.GetString(2);
            var dispPath = reader.GetString(3);
            var dirPath = reader.GetString(4);
            var fileName = reader.GetString(5);
            var ext = reader.GetString(6);
            var size = reader.GetInt64(7);
            var mtime = SqliteTime.Read(reader.GetString(8));
            var dateAdded = SqliteTime.Read(reader.GetString(9));
            var status = reader.GetString(10) == "Present" ? MediaItemStatus.Present : MediaItemStatus.Missing;
            var isFav = !reader.IsDBNull(11) && reader.GetInt32(11) != 0;
            var rating = reader.IsDBNull(12) ? (int?)null : reader.GetInt32(12);

            DateTimeOffset? dateTaken = reader.IsDBNull(13) ? null : SqliteTime.Read(reader.GetString(13));
            double? lat = reader.IsDBNull(14) ? null : reader.GetDouble(14);
            double? lon = reader.IsDBNull(15) ? null : reader.GetDouble(15);
            string? thumbRel = reader.IsDBNull(16) ? null : reader.GetString(16);

            var item = new MediaItem(
                Id: id,
                LibraryId: libId,
                NormalizedPath: normPath,
                DisplayPath: dispPath,
                DirectoryPath: dirPath,
                FileName: fileName,
                Extension: ext,
                FileSizeBytes: size,
                LastWriteTimeUtc: mtime,
                DateAddedUtc: dateAdded,
                Status: status,
                IsFavorite: isFav,
                Rating: rating);

            list.Add((item, dateTaken, lat, lon, thumbRel));
        }

        return list;
    }

    private static async Task<Dictionary<long, List<string>>> LoadVisionTagsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT media_item_id, content
            FROM vision_suggestion
            WHERE kind = 'Tag' AND status IN ('Pending', 'Accepted', 'Edited');
            """;

        var result = new Dictionary<long, List<string>>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var itemId = reader.GetInt64(0);
                var content = reader.GetString(1);

                if (!result.TryGetValue(itemId, out var list))
                {
                    list = [];
                    result[itemId] = list;
                }

                list.Add(content);
            }
        }
        catch (SqliteException)
        {
            // Table might not exist in unmigrated or minimal test environments
        }

        return result;
    }

    private static async Task<Dictionary<long, List<(long Id, string Name)>>> LoadPersonMapAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT df.media_item_id, p.id, p.name
            FROM person_face pf
            JOIN detected_face df ON df.id = pf.face_id
            JOIN person p ON p.id = pf.person_id;
            """;

        var result = new Dictionary<long, List<(long Id, string Name)>>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var itemId = reader.GetInt64(0);
            var personId = reader.GetInt64(1);
            var personName = reader.GetString(2);

            if (!result.TryGetValue(itemId, out var list))
            {
                list = [];
                result[itemId] = list;
            }

            list.Add((personId, personName));
        }

        return result;
    }
}
