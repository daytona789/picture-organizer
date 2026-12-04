using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqlitePersonRepository(SqliteCatalogDatabase database) : IPersonRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<PersonSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.id, p.name,
                   COUNT(pf.face_id) AS face_count,
                   COUNT(DISTINCT df.media_item_id) AS photo_count,
                   (SELECT df2.media_item_id FROM person_face pf2 JOIN detected_face df2 ON df2.id = pf2.face_id WHERE pf2.person_id = p.id ORDER BY df2.detection_score DESC LIMIT 1) AS cover_media_id,
                   (SELECT grid.relative_path FROM person_face pf2 JOIN detected_face df2 ON df2.id = pf2.face_id LEFT JOIN thumbnail grid ON grid.media_item_id = df2.media_item_id AND grid.variant = 'Grid' WHERE pf2.person_id = p.id ORDER BY df2.detection_score DESC LIMIT 1) AS cover_thumb
            FROM person p
            LEFT JOIN person_face pf ON pf.person_id = p.id
            LEFT JOIN detected_face df ON df.id = pf.face_id
            GROUP BY p.id
            ORDER BY p.name COLLATE NOCASE;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var list = new List<PersonSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            var name = reader.GetString(1);
            var faceCount = Convert.ToInt32(reader.GetValue(2));
            var photoCount = Convert.ToInt32(reader.GetValue(3));
            long? coverMediaId = reader.IsDBNull(4) ? null : reader.GetInt64(4);
            string? coverThumb = reader.IsDBNull(5) ? null : reader.GetString(5)?.Replace('\\', '/').TrimStart('/');

            list.Add(new PersonSummary(
                id,
                name,
                faceCount,
                photoCount,
                coverMediaId,
                coverThumb));
        }

        return list;
    }

    public async Task<Person?> FindByIdAsync(long personId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_at_utc FROM person WHERE id = $id;";
        command.Parameters.AddWithValue("$id", personId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new Person(
            reader.GetInt64(0),
            reader.GetString(1),
            SqliteTime.Read(reader.GetString(2)));
    }

    public async Task<Person?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_at_utc FROM person WHERE name = $name COLLATE NOCASE LIMIT 1;";
        command.Parameters.AddWithValue("$name", name.Trim());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new Person(
            reader.GetInt64(0),
            reader.GetString(1),
            SqliteTime.Read(reader.GetString(2)));
    }

    public async Task<Person> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = _database.OpenConnection();
        var now = DateTimeOffset.UtcNow;
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO person (name, created_at_utc) VALUES ($name, $createdAtUtc) RETURNING id;";
            insert.Parameters.AddWithValue("$name", name.Trim());
            insert.Parameters.AddWithValue("$createdAtUtc", SqliteTime.Write(now));
            try
            {
                var id = await insert.ExecuteScalarAsync(cancellationToken);
                return new Person((long)(id ?? 0L), name.Trim(), now);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.SqliteExtendedErrorCode != 787)
            {
                throw new DuplicateEntityException($"A person named '{name}' already exists.");
            }
        }
    }

    public async Task RenameAsync(long personId, string newName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE person SET name = $name WHERE id = $id;";
        command.Parameters.AddWithValue("$name", newName.Trim());
        command.Parameters.AddWithValue("$id", personId);

        var rows = await command.ExecuteNonQueryAsync(cancellationToken);
        if (rows == 0)
        {
            throw new KeyNotFoundException($"Person {personId} does not exist.");
        }
    }

    public async Task DeleteAsync(long personId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM person WHERE id = $id;";
        command.Parameters.AddWithValue("$id", personId);

        var rows = await command.ExecuteNonQueryAsync(cancellationToken);
        if (rows == 0)
        {
            throw new KeyNotFoundException($"Person {personId} does not exist.");
        }
    }

    public async Task AssignFaceAsync(long personId, long faceId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO person_face (person_id, face_id, assigned_at_utc)
            VALUES ($personId, $faceId, $assignedAtUtc)
            ON CONFLICT(face_id) DO UPDATE SET
                person_id = excluded.person_id,
                assigned_at_utc = excluded.assigned_at_utc;
            """;
        command.Parameters.AddWithValue("$personId", personId);
        command.Parameters.AddWithValue("$faceId", faceId);
        command.Parameters.AddWithValue("$assignedAtUtc", SqliteTime.Write(DateTimeOffset.UtcNow));

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787)
        {
            throw new InvalidOperationException("Unknown person or face id.", ex);
        }
    }

    public async Task UnassignFaceAsync(long faceId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM person_face WHERE face_id = $faceId;";
        command.Parameters.AddWithValue("$faceId", faceId);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task MergePersonsAsync(long sourcePersonId, long targetPersonId, CancellationToken cancellationToken = default)
    {
        if (sourcePersonId == targetPersonId)
        {
            return;
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE person_face
                SET person_id = $targetId, assigned_at_utc = $assignedAtUtc
                WHERE person_id = $sourceId;
                """;
            update.Parameters.AddWithValue("$targetId", targetPersonId);
            update.Parameters.AddWithValue("$sourceId", sourcePersonId);
            update.Parameters.AddWithValue("$assignedAtUtc", SqliteTime.Write(DateTimeOffset.UtcNow));
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM person WHERE id = $sourceId;";
            delete.Parameters.AddWithValue("$sourceId", sourcePersonId);
            var rows = await delete.ExecuteNonQueryAsync(cancellationToken);
            if (rows == 0)
            {
                throw new KeyNotFoundException($"Source person {sourcePersonId} does not exist.");
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PersistedFace>> GetFacesForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT df.id, df.media_item_id, df.x, df.y, df.width, df.height, df.detection_score,
                   df.source_file_size_bytes, df.source_last_write_time_utc, df.detected_at_utc,
                   p.id, p.name
            FROM detected_face df
            LEFT JOIN person_face pf ON pf.face_id = df.id
            LEFT JOIN person p ON p.id = pf.person_id
            WHERE df.media_item_id = $mediaItemId
            ORDER BY df.id ASC;
            """;
        command.Parameters.AddWithValue("$mediaItemId", mediaItemId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var list = new List<PersistedFace>();
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new PersistedFace(
                Id: reader.GetInt64(0),
                MediaItemId: reader.GetInt64(1),
                X: reader.GetInt32(2),
                Y: reader.GetInt32(3),
                Width: reader.GetInt32(4),
                Height: reader.GetInt32(5),
                DetectionScore: (float)reader.GetDouble(6),
                SourceFileSizeBytes: reader.GetInt64(7),
                SourceLastWriteTimeUtc: SqliteTime.Read(reader.GetString(8)),
                DetectedAtUtc: SqliteTime.Read(reader.GetString(9)),
                PersonId: reader.IsDBNull(10) ? null : reader.GetInt64(10),
                PersonName: reader.IsDBNull(11) ? null : reader.GetString(11)));
        }

        return list;
    }

    public async Task DeleteFaceAsync(long faceId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM detected_face WHERE id = $faceId;";
        command.Parameters.AddWithValue("$faceId", faceId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task StoreFacesForMediaItemAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        IReadOnlyList<DetectedFace> faces,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM detected_face WHERE media_item_id = $mediaId;";
            delete.Parameters.AddWithValue("$mediaId", mediaItemId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        var nowUtc = SqliteTime.Write(DateTimeOffset.UtcNow);
        var mtimeUtc = SqliteTime.Write(lastWriteTimeUtc);

        foreach (var face in faces)
        {
            long faceId;
            using (var insertFace = connection.CreateCommand())
            {
                insertFace.Transaction = transaction;
                insertFace.CommandText = """
                    INSERT INTO detected_face (
                        media_item_id, x, y, width, height, detection_score,
                        source_file_size_bytes, source_last_write_time_utc, detected_at_utc
                    ) VALUES (
                        $mediaId, $x, $y, $w, $h, $score, $size, $mtime, $now
                    );
                    SELECT last_insert_rowid();
                    """;
                insertFace.Parameters.AddWithValue("$mediaId", mediaItemId);
                insertFace.Parameters.AddWithValue("$x", face.X);
                insertFace.Parameters.AddWithValue("$y", face.Y);
                insertFace.Parameters.AddWithValue("$w", face.Width);
                insertFace.Parameters.AddWithValue("$h", face.Height);
                insertFace.Parameters.AddWithValue("$score", face.DetectionScore);
                insertFace.Parameters.AddWithValue("$size", fileSizeBytes);
                insertFace.Parameters.AddWithValue("$mtime", mtimeUtc);
                insertFace.Parameters.AddWithValue("$now", nowUtc);

                var idResult = await insertFace.ExecuteScalarAsync(cancellationToken);
                faceId = (long)(idResult ?? 0L);
            }

            if (face.Embedding.Length > 0)
            {
                using var insertEmb = connection.CreateCommand();
                insertEmb.Transaction = transaction;
                insertEmb.CommandText = """
                    INSERT INTO face_embedding (face_id, algo_version, vector, embedded_at_utc)
                    VALUES ($faceId, 'sface-128-v1', $vector, $now);
                    """;
                insertEmb.Parameters.AddWithValue("$faceId", faceId);
                insertEmb.Parameters.AddWithValue("$vector", EmbeddingCodec.ToBlob(face.Embedding));
                insertEmb.Parameters.AddWithValue("$now", nowUtc);
                await insertEmb.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
