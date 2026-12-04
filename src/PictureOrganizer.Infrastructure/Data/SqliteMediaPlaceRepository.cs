using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Places;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteMediaPlaceRepository : IMediaPlaceRepository
{
    private readonly SqliteCatalogDatabase _database;
    private readonly IOfflineReverseGeocoder _geocoder;

    public SqliteMediaPlaceRepository(SqliteCatalogDatabase database, IOfflineReverseGeocoder geocoder)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _geocoder = geocoder ?? throw new ArgumentNullException(nameof(geocoder));
    }

    public async Task UpsertAsync(MediaPlace place, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(place);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO media_place (media_item_id, country_code, country_name, admin_region, city_name, latitude, longitude)
            VALUES ($id, $countryCode, $countryName, $adminRegion, $cityName, $latitude, $longitude)
            ON CONFLICT(media_item_id) DO UPDATE SET
                country_code = excluded.country_code,
                country_name = excluded.country_name,
                admin_region = excluded.admin_region,
                city_name = excluded.city_name,
                latitude = excluded.latitude,
                longitude = excluded.longitude;
            """;

        command.Parameters.AddWithValue("$id", place.MediaItemId);
        command.Parameters.AddWithValue("$countryCode", place.CountryCode);
        command.Parameters.AddWithValue("$countryName", place.CountryName);
        command.Parameters.AddWithValue("$adminRegion", (object?)place.AdminRegion ?? DBNull.Value);
        command.Parameters.AddWithValue("$cityName", place.CityName);
        command.Parameters.AddWithValue("$latitude", place.Latitude);
        command.Parameters.AddWithValue("$longitude", place.Longitude);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<MediaPlace?> FindByMediaItemIdAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT media_item_id, country_code, country_name, admin_region, city_name, latitude, longitude
            FROM media_place
            WHERE media_item_id = $id;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new MediaPlace(
            MediaItemId: reader.GetInt64(0),
            CountryCode: reader.GetString(1),
            CountryName: reader.GetString(2),
            AdminRegion: reader.IsDBNull(3) ? null : reader.GetString(3),
            CityName: reader.GetString(4),
            Latitude: reader.GetDouble(5),
            Longitude: reader.GetDouble(6));
    }

    public async Task<int> SyncUnindexedPlacesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        var pending = new List<(long Id, double Lat, double Lon)>();

        using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT mm.media_item_id, mm.gps_latitude, mm.gps_longitude
                FROM media_metadata mm
                LEFT JOIN media_place mp ON mp.media_item_id = mm.media_item_id
                WHERE mm.gps_latitude IS NOT NULL
                  AND mm.gps_longitude IS NOT NULL
                  AND mp.media_item_id IS NULL;
                """;

            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                pending.Add((reader.GetInt64(0), reader.GetDouble(1), reader.GetDouble(2)));
            }
        }

        if (pending.Count == 0)
        {
            return 0;
        }

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO media_place (media_item_id, country_code, country_name, admin_region, city_name, latitude, longitude)
            VALUES ($id, $countryCode, $countryName, $adminRegion, $cityName, $latitude, $longitude)
            ON CONFLICT(media_item_id) DO UPDATE SET
                country_code = excluded.country_code,
                country_name = excluded.country_name,
                admin_region = excluded.admin_region,
                city_name = excluded.city_name,
                latitude = excluded.latitude,
                longitude = excluded.longitude;
            """;

        var pId = insert.Parameters.Add("$id", SqliteType.Integer);
        var pCc = insert.Parameters.Add("$countryCode", SqliteType.Text);
        var pCn = insert.Parameters.Add("$countryName", SqliteType.Text);
        var pAr = insert.Parameters.Add("$adminRegion", SqliteType.Text);
        var pCity = insert.Parameters.Add("$cityName", SqliteType.Text);
        var pLat = insert.Parameters.Add("$latitude", SqliteType.Real);
        var pLon = insert.Parameters.Add("$longitude", SqliteType.Real);

        int count = 0;
        foreach (var (id, lat, lon) in pending)
        {
            var place = _geocoder.FindNearestPlace(lat, lon);
            if (place is null)
            {
                continue;
            }

            pId.Value = id;
            pCc.Value = place.CountryCode;
            pCn.Value = place.CountryName;
            pAr.Value = (object?)place.AdminRegion ?? DBNull.Value;
            pCity.Value = place.CityName;
            pLat.Value = lat;
            pLon.Value = lon;

            await insert.ExecuteNonQueryAsync(cancellationToken);
            count++;
        }

        await transaction.CommitAsync(cancellationToken);
        return count;
    }
}
