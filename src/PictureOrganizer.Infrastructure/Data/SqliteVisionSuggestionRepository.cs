using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>SQLite storage for vision suggestions (ADR 0019). Explicit parameterized SQL per ADR 0006.</summary>
public sealed class SqliteVisionSuggestionRepository(SqliteCatalogDatabase database) : IVisionSuggestionRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task ReplacePendingAsync(
        long mediaItemId,
        string? caption,
        IReadOnlyList<string> tags,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText =
            """
            DELETE FROM vision_suggestion
            WHERE media_item_id = $item AND status = 'Pending';
            """;
        delete.Parameters.AddWithValue("$item", mediaItemId);
        await delete.ExecuteNonQueryAsync(cancellationToken);

        var now = SqliteTime.Write(DateTimeOffset.UtcNow);

        if (!string.IsNullOrWhiteSpace(caption))
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                """
                INSERT INTO vision_suggestion (media_item_id, kind, content, status, model_id, created_at_utc)
                VALUES ($item, 'Caption', $content, 'Pending', $model, $now);
                """;
            insert.Parameters.AddWithValue("$item", mediaItemId);
            insert.Parameters.AddWithValue("$content", caption.Trim());
            insert.Parameters.AddWithValue("$model", modelId);
            insert.Parameters.AddWithValue("$now", now);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var rawTag in tags)
        {
            var tag = rawTag.Trim();
            if (tag.Length == 0)
            {
                continue;
            }

            // INSERT OR IGNORE: repeated tag strings within one AI pass collapse to one row.
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                """
                INSERT OR IGNORE INTO vision_suggestion (media_item_id, kind, content, status, model_id, created_at_utc)
                VALUES ($item, 'Tag', $content, 'Pending', $model, $now);
                """;
            insert.Parameters.AddWithValue("$item", mediaItemId);
            insert.Parameters.AddWithValue("$content", tag);
            insert.Parameters.AddWithValue("$model", modelId);
            insert.Parameters.AddWithValue("$now", now);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VisionSuggestion>> GetForMediaItemAsync(
        long mediaItemId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, media_item_id, kind, content, status, model_id, created_at_utc, decided_at_utc
            FROM vision_suggestion
            WHERE media_item_id = $item
            ORDER BY CASE status WHEN 'Pending' THEN 0 ELSE 1 END,
                     kind,
                     id DESC;
            """;
        command.Parameters.AddWithValue("$item", mediaItemId);

        var results = new List<VisionSuggestion>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(ReadSuggestion(reader));
        }

        return results;
    }

    public async Task<VisionSuggestion> DecideAsync(
        long suggestionId,
        VisionSuggestionStatus decision,
        CancellationToken cancellationToken = default)
    {
        if (decision is not (VisionSuggestionStatus.Accepted or VisionSuggestionStatus.Rejected or VisionSuggestionStatus.Edited))
        {
            throw new ArgumentException("Only Accepted, Rejected, or Edited are valid decisions.", nameof(decision));
        }

        await using var connection = _database.OpenConnection();

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE vision_suggestion
            SET status = $status, decided_at_utc = $now
            WHERE id = $id
            RETURNING id, media_item_id, kind, content, status, model_id, created_at_utc, decided_at_utc;
            """;
        command.Parameters.AddWithValue("$status", decision.ToString());
        command.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$id", suggestionId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new DuplicateEntityException($"Vision suggestion {suggestionId} was not found.");
        }

        return ReadSuggestion(reader);
    }

    public async Task<string?> GetAcceptedCaptionAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT content FROM vision_suggestion
            WHERE media_item_id = $item AND kind = 'Caption' AND status IN ('Accepted', 'Edited')
            ORDER BY decided_at_utc DESC, id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$item", mediaItemId);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result as string;
    }

    private static VisionSuggestion ReadSuggestion(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            ParseKind(reader.GetString(2)),
            reader.GetString(3),
            ParseStatus(reader.GetString(4)),
            reader.GetString(5),
            SqliteTime.Read(reader.GetString(6)),
            reader.IsDBNull(7) ? null : SqliteTime.Read(reader.GetString(7)));

    private static VisionSuggestionKind ParseKind(string value) => value switch
    {
        "Caption" => VisionSuggestionKind.Caption,
        "Tag" => VisionSuggestionKind.Tag,
        _ => throw new InvalidOperationException($"Unknown suggestion kind '{value}'."),
    };

    private static VisionSuggestionStatus ParseStatus(string value) => value switch
    {
        "Pending" => VisionSuggestionStatus.Pending,
        "Accepted" => VisionSuggestionStatus.Accepted,
        "Rejected" => VisionSuggestionStatus.Rejected,
        "Edited" => VisionSuggestionStatus.Edited,
        _ => throw new InvalidOperationException($"Unknown suggestion status '{value}'."),
    };
}
