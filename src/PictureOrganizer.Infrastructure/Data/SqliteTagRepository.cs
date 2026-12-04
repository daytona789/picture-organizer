using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteTagRepository(SqliteCatalogDatabase database) : ITagRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_at_utc FROM tag ORDER BY name COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await ReadTagsAsync(reader, cancellationToken);
    }

    public async Task<Tag> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = _database.OpenConnection();
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO tag (name, created_at_utc)
                VALUES ($name, $createdAtUtc)
                RETURNING id;
                """;
            insert.Parameters.AddWithValue("$name", name.Trim());
            insert.Parameters.AddWithValue("$createdAtUtc", SqliteTime.Write(DateTimeOffset.UtcNow));
            try
            {
                var id = await insert.ExecuteScalarAsync(cancellationToken);
                return new Tag((long)(id ?? 0L), name.Trim(), DateTimeOffset.UtcNow);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.SqliteExtendedErrorCode != 787)
            {
                throw new DuplicateEntityException($"A tag named '{name}' already exists.");
            }
        }
    }

    public async Task<Tag?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_at_utc FROM tag WHERE name = $name COLLATE NOCASE LIMIT 1;";
        command.Parameters.AddWithValue("$name", name.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new Tag(
            reader.GetInt64(0),
            reader.GetString(1),
            SqliteTime.Read(reader.GetString(2)));
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM tag WHERE id = $id;"; // media_tag rows cascade.
        command.Parameters.AddWithValue("$id", id);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Tag {id} does not exist.");
        }
    }

    public async Task AssignToMediaItemAsync(
        long mediaItemId,
        long tagId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO media_tag (media_item_id, tag_id) VALUES ($itemId, $tagId);";
        command.Parameters.AddWithValue("$itemId", mediaItemId);
        command.Parameters.AddWithValue("$tagId", tagId);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.SqliteExtendedErrorCode != 787)
        {
            throw new DuplicateEntityException($"Tag {tagId} is already assigned to media item {mediaItemId}.");
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787)
        {
            throw new InvalidOperationException("Unknown media item or tag.", ex);
        }
    }

    public async Task<BulkWriteResult> AssignToMediaItemsAsync(
        IReadOnlyList<long> mediaItemIds,
        long tagId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaItemIds);
        if (mediaItemIds.Count == 0)
        {
            return BulkWriteResult.Empty;
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO media_tag (media_item_id, tag_id) VALUES ($itemId, $tagId);";
        command.Parameters.AddWithValue("$tagId", tagId);
        var itemParam = command.Parameters.Add("$itemId", SqliteType.Integer);

        var changed = new List<long>(mediaItemIds.Count);
        var skipped = new List<long>();
        foreach (var id in mediaItemIds)
        {
            itemParam.Value = id;
            var rows = await command.ExecuteNonQueryAsync(cancellationToken);
            (rows > 0 ? changed : skipped).Add(id);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BulkWriteResult(changed, skipped);
    }

    public async Task RemoveFromMediaItemAsync(
        long mediaItemId,
        long tagId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM media_tag WHERE media_item_id = $itemId AND tag_id = $tagId;";
        command.Parameters.AddWithValue("$itemId", mediaItemId);
        command.Parameters.AddWithValue("$tagId", tagId);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Tag {tagId} is not assigned to media item {mediaItemId}.");
        }
    }

    public async Task<IReadOnlyList<Tag>> GetForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.id, t.name, t.created_at_utc
            FROM media_tag mt
            JOIN tag t ON t.id = mt.tag_id
            WHERE mt.media_item_id = $itemId
            ORDER BY t.name COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$itemId", mediaItemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await ReadTagsAsync(reader, cancellationToken);
    }

    private static async Task<IReadOnlyList<Tag>> ReadTagsAsync(SqliteDataReader reader, CancellationToken cancellationToken)
    {
        var tags = new List<Tag>();
        while (await reader.ReadAsync(cancellationToken))
        {
            tags.Add(new Tag(reader.GetInt64(0), reader.GetString(1), SqliteTime.Read(reader.GetString(2))));
        }

        return tags;
    }
}
