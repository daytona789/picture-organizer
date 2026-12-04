using System.Globalization;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// SQLite-backed implementation of <see cref="IOcrRepository"/> (ADR 0024).
/// </summary>
public sealed class SqliteOcrRepository(SqliteCatalogDatabase database) : IOcrRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<OcrRecord?> FindByMediaItemIdAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT media_item_id, full_text, line_count, word_count,
                   source_file_size_bytes, source_last_write_time_utc, extracted_at_utc
            FROM ocr_result
            WHERE media_item_id = $id;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            return new OcrRecord(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt64(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
        }

        return null;
    }

    public async Task StoreAsync(
        long mediaItemId,
        string fullText,
        int lineCount,
        int wordCount,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastWriteTimeUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fullText);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ocr_result (
                media_item_id, full_text, line_count, word_count,
                source_file_size_bytes, source_last_write_time_utc, extracted_at_utc
            ) VALUES (
                $id, $text, $lines, $words,
                $size, $lastWrite, $extracted
            )
            ON CONFLICT(media_item_id) DO UPDATE SET
                full_text = excluded.full_text,
                line_count = excluded.line_count,
                word_count = excluded.word_count,
                source_file_size_bytes = excluded.source_file_size_bytes,
                source_last_write_time_utc = excluded.source_last_write_time_utc,
                extracted_at_utc = excluded.extracted_at_utc;
            """;

        command.Parameters.AddWithValue("$id", mediaItemId);
        command.Parameters.AddWithValue("$text", fullText);
        command.Parameters.AddWithValue("$lines", lineCount);
        command.Parameters.AddWithValue("$words", wordCount);
        command.Parameters.AddWithValue("$size", sourceFileSizeBytes);
        command.Parameters.AddWithValue("$lastWrite", sourceLastWriteTimeUtc.ToString("O"));
        command.Parameters.AddWithValue("$extracted", DateTimeOffset.UtcNow.ToString("O"));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task DeleteAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ocr_result WHERE media_item_id = $id;";
        command.Parameters.AddWithValue("$id", mediaItemId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<long>> GetStaleOrMissingMediaItemIdsAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id
            FROM media_item m
            LEFT JOIN ocr_result o ON o.media_item_id = m.id
            WHERE m.library_id = $libraryId
              AND m.status = 'Present'
              AND (
                  o.media_item_id IS NULL
                  OR o.source_file_size_bytes != m.file_size_bytes
                  OR o.source_last_write_time_utc != m.last_write_time_utc
              );
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);

        var list = new List<long>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(reader.GetInt64(0));
        }

        return list;
    }
}
