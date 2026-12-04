using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Places;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqlitePlacesQuery : IPlacesQuery
{
    private readonly SqliteCatalogDatabase _database;
    private readonly IMediaPlaceRepository _placeRepository;

    public SqlitePlacesQuery(SqliteCatalogDatabase database, IMediaPlaceRepository placeRepository)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _placeRepository = placeRepository ?? throw new ArgumentNullException(nameof(placeRepository));
    }

    public async Task<IReadOnlyList<PlaceHierarchy>> GetPlacesHierarchyAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        // First, sync any unindexed GPS coordinates
        await _placeRepository.SyncUnindexedPlacesAsync(cancellationToken);

        var countries = await GetCountriesAsync(libraryId, cancellationToken);
        var result = new List<PlaceHierarchy>(countries.Count);

        foreach (var country in countries)
        {
            var cities = await GetCitiesAsync(libraryId, country.CountryName, cancellationToken);
            result.Add(new PlaceHierarchy(
                CountryName: country.CountryName,
                Cities: cities,
                TotalPhotos: country.PhotoCount,
                CoverThumbnailRelativePath: country.CoverThumbnailRelativePath));
        }

        return result;
    }

    public async Task<IReadOnlyList<PlaceSummary>> GetCountriesAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        await _placeRepository.SyncUnindexedPlacesAsync(cancellationToken);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT mp.country_name,
                   COUNT(*) AS photo_count,
                   (SELECT t.relative_path
                    FROM media_item m2
                    JOIN media_place mp2 ON mp2.media_item_id = m2.id
                    JOIN thumbnail t ON t.media_item_id = m2.id AND t.variant = 'Grid'
                    WHERE m2.status = 'Present'
                      AND m2.library_id = $libraryId
                      AND mp2.country_name = mp.country_name
                    ORDER BY m2.id DESC
                    LIMIT 1) AS cover_thumbnail
            FROM media_item m
            JOIN media_place mp ON mp.media_item_id = m.id
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
            GROUP BY mp.country_name
            ORDER BY photo_count DESC, mp.country_name ASC;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);

        var list = new List<PlaceSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var country = reader.GetString(0);
            var count = reader.GetInt32(1);
            var cover = reader.IsDBNull(2) ? null : NormalizeRelativePath(reader.GetString(2));
            list.Add(new PlaceSummary(country, null, count, cover));
        }

        return list;
    }

    public async Task<IReadOnlyList<PlaceSummary>> GetCitiesAsync(long libraryId, string countryName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(countryName);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT mp.city_name,
                   COUNT(*) AS photo_count,
                   (SELECT t.relative_path
                    FROM media_item m2
                    JOIN media_place mp2 ON mp2.media_item_id = m2.id
                    JOIN thumbnail t ON t.media_item_id = m2.id AND t.variant = 'Grid'
                    WHERE m2.status = 'Present'
                      AND m2.library_id = $libraryId
                      AND mp2.country_name = $countryName
                      AND mp2.city_name = mp.city_name
                    ORDER BY m2.id DESC
                    LIMIT 1) AS cover_thumbnail
            FROM media_item m
            JOIN media_place mp ON mp.media_item_id = m.id
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
              AND mp.country_name = $countryName
            GROUP BY mp.city_name
            ORDER BY photo_count DESC, mp.city_name ASC;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$countryName", countryName);

        var list = new List<PlaceSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var city = reader.GetString(0);
            var count = reader.GetInt32(1);
            var cover = reader.IsDBNull(2) ? null : NormalizeRelativePath(reader.GetString(2));
            list.Add(new PlaceSummary(countryName, city, count, cover));
        }

        return list;
    }

    public async Task<GalleryPageResult> QueryPlacePhotosAsync(
        long libraryId,
        string? countryName,
        string? cityName,
        int limit,
        int offset,
        CancellationToken cancellationToken = default)
    {
        await _placeRepository.SyncUnindexedPlacesAsync(cancellationToken);

        await using var connection = _database.OpenConnection();

        int total;
        using (var countCmd = connection.CreateCommand())
        {
            countCmd.CommandText = """
                SELECT COUNT(*)
                FROM media_item m
                JOIN media_place mp ON mp.media_item_id = m.id
                WHERE m.status = 'Present'
                  AND m.library_id = $libraryId
                  AND ($countryName IS NULL OR mp.country_name = $countryName)
                  AND ($cityName IS NULL OR mp.city_name = $cityName);
                """;
            countCmd.Parameters.AddWithValue("$libraryId", libraryId);
            countCmd.Parameters.AddWithValue("$countryName", (object?)countryName ?? DBNull.Value);
            countCmd.Parameters.AddWithValue("$cityName", (object?)cityName ?? DBNull.Value);

            var countResult = await countCmd.ExecuteScalarAsync(cancellationToken);
            total = Convert.ToInt32(countResult);
        }

        if (total == 0 || offset >= total)
        {
            return new GalleryPageResult([], total, false);
        }

        var entries = new List<GalleryEntry>(Math.Min(limit, total));
        using (var queryCmd = connection.CreateCommand())
        {
            queryCmd.CommandText = """
                SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                       mm.date_taken_utc, mm.width_px, mm.height_px,
                       COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                       mm.gps_latitude, mm.gps_longitude,
                       mm.duration_seconds,
                       grid.relative_path,
                       m.favorite, m.rating
                FROM media_item m
                JOIN media_place mp ON mp.media_item_id = m.id
                LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
                LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
                WHERE m.status = 'Present'
                  AND m.library_id = $libraryId
                  AND ($countryName IS NULL OR mp.country_name = $countryName)
                  AND ($cityName IS NULL OR mp.city_name = $cityName)
                ORDER BY m.capture_date_utc DESC, m.id DESC
                LIMIT $limit OFFSET $offset;
                """;
            queryCmd.Parameters.AddWithValue("$libraryId", libraryId);
            queryCmd.Parameters.AddWithValue("$countryName", (object?)countryName ?? DBNull.Value);
            queryCmd.Parameters.AddWithValue("$cityName", (object?)cityName ?? DBNull.Value);
            queryCmd.Parameters.AddWithValue("$limit", limit);
            queryCmd.Parameters.AddWithValue("$offset", offset);

            await using var reader = await queryCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(SqliteGalleryQuery.ReadEntry(reader));
            }
        }

        var hasMore = offset + entries.Count < total;
        return new GalleryPageResult(entries, total, hasMore);
    }

    public async Task<int> GetGeotaggedCountAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        await _placeRepository.SyncUnindexedPlacesAsync(cancellationToken);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM media_item m
            JOIN media_place mp ON mp.media_item_id = m.id
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    private static string NormalizeRelativePath(string path) =>
        path.Replace('\\', '/');
}
