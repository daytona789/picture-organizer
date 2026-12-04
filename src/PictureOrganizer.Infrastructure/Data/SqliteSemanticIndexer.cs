using System.IO;

using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Incremental embedding indexer (ADR 0017). Stage 1 lists Present processable files
/// with any cached embedding; stage 2 embeds files without a fresh entry (version +
/// size/mtime vs the LIVE file) through the local ONNX model; vectors are stored as
/// little-endian float32 BLOBs. Undecodable files count as skipped, never fatal. When
/// no model pack is installed the run reports that instead of doing work or throwing.
/// </summary>
public sealed class SqliteSemanticIndexer(SqliteCatalogDatabase database, IImageTextEmbedder embedder) : ISemanticIndexer
{
    /// <summary>Bumped when the embedding model or its dimensionality changes.</summary>
    public const string AlgoVersion = "clip-vit-b32-512-v1";

    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly IImageTextEmbedder _embedder = embedder ?? throw new ArgumentNullException(nameof(embedder));

    public async Task<SemanticIndexResult> IndexAsync(
        long libraryId,
        IProgress<SemanticIndexProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var info = _embedder.Describe();
        if (!info.IsAvailable)
        {
            return new SemanticIndexResult(0, 0, 0, info.UnavailableReason ?? "model not installed.");
        }

        var candidates = await LoadCandidatesAsync(libraryId, cancellationToken);

        var indexed = 0;
        var reused = 0;
        var skipped = 0;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (candidate.CachedVectorBytes is not null)
            {
                reused++;
                continue;
            }

            var result = await _embedder.EmbedImageAsync(candidate.DisplayPath, cancellationToken);
            if (!result.Success || result.Vector is null)
            {
                skipped++; // Undecodable/unreadable: report and move on.
                continue;
            }

            await StoreAsync(
                candidate.MediaItemId,
                candidate.LiveLengthBytes,
                candidate.LiveLastWriteTimeUtc,
                EmbeddingCodec.ToBlob(result.Vector.Values),
                cancellationToken);
            indexed++;

            progress?.Report(new SemanticIndexProgress(indexed + reused, candidates.Count));
        }

        progress?.Report(new SemanticIndexProgress(candidates.Count, candidates.Count));

        return new SemanticIndexResult(indexed, reused, skipped, null);
    }

    internal async Task<List<Candidate>> LoadCandidatesAsync(long libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.display_path,
                   m.file_size_bytes, m.last_write_time_utc,
                   ie.algo_version, ie.vector, ie.source_file_size_bytes, ie.source_last_write_time_utc
            FROM media_item m
            LEFT JOIN image_embedding ie ON ie.media_item_id = m.id
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
            ORDER BY m.id;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$extensions", SqliteSearchQuery.BuildExtensionJson());

        var candidates = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            // Fresh only when version matches AND stamps match the LIVE file.
            byte[]? cached = null;
            long liveLength = reader.GetInt64(2);
            DateTimeOffset liveMtime = SqliteTime.Read(reader.GetString(3));
            if (!reader.IsDBNull(4) && reader.GetString(4) == AlgoVersion)
            {
                try
                {
                    var info = new FileInfo(reader.GetString(1));
                    if (info.Exists)
                    {
                        liveLength = info.Length;
                        liveMtime = info.LastWriteTimeUtc;
                        if (reader.GetInt64(6) == info.Length && SqliteTime.Read(reader.GetString(7)).Equals(info.LastWriteTimeUtc))
                        {
                            cached = (byte[])reader.GetValue(5);
                        }
                    }
                }
                catch (IOException)
                {
                    // Unstatable file: drop the cache so stage 2 attempts an embed.
                }
            }

            candidates.Add(new Candidate(reader.GetInt64(0), reader.GetString(1), cached, liveLength, liveMtime));
        }

        return candidates;
    }

    private async Task StoreAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        byte[] vectorBlob,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO image_embedding (media_item_id, algo_version, vector, source_file_size_bytes, source_last_write_time_utc, indexed_at_utc)
            VALUES ($id, $algo, $vector, $size, $mtime, $now)
            ON CONFLICT(media_item_id) DO UPDATE SET
                algo_version = $algo,
                vector = $vector,
                source_file_size_bytes = $size,
                source_last_write_time_utc = $mtime,
                indexed_at_utc = $now;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);
        command.Parameters.AddWithValue("$algo", AlgoVersion);
        command.Parameters.AddWithValue("$vector", vectorBlob);
        command.Parameters.AddWithValue("$size", fileSizeBytes);
        command.Parameters.AddWithValue("$mtime", SqliteTime.Write(lastWriteTimeUtc));
        command.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal sealed record Candidate(
        long MediaItemId,
        string DisplayPath,
        byte[]? CachedVectorBytes,
        long LiveLengthBytes,
        DateTimeOffset LiveLastWriteTimeUtc);
}

/// <summary>float32 ↔ BLOB conversion for stored embedding vectors.</summary>
internal static class EmbeddingCodec
{
    public static byte[] ToBlob(float[] values)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(values.Length);
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static float[] FromBlob(byte[] blob)
    {
        if (blob.Length == 0 || blob.Length % sizeof(float) != 0)
        {
            throw new FormatException("Embedding blob length is not a whole number of floats.");
        }

        var values = new float[blob.Length / sizeof(float)];
        Buffer.BlockCopy(blob, 0, values, 0, blob.Length);
        return values;
    }
}
