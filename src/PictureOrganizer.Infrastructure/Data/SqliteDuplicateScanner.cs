using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Exact duplicate detection (ADR 0013). Stage 1 finds size collisions in SQL; stage 2
/// streams SHA-256 over candidate files that lack a fresh cached hash (size+mtime match
/// reuses the cache — unchanged files are never re-read); stage 3 groups equal hashes.
/// Files are opened read-only via File.OpenRead. Nothing is modified or deleted.
/// </summary>
public sealed class SqliteDuplicateScanner(SqliteCatalogDatabase database) : IDuplicateScanner
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<DuplicateScanResult> ScanAsync(
        long libraryId,
        IProgress<DuplicateScanProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var candidates = await LoadCandidatesAsync(libraryId, cancellationToken);

        var hashed = 0;
        var reused = 0;
        var skipped = 0;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (candidate.CachedSha256Hex is not null)
            {
                reused++;
                continue;
            }

            string shaHex;
            try
            {
                await using var stream = File.OpenRead(candidate.Item.DisplayPath);
                shaHex = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            }
            catch (IOException)
            {
                skipped++; // Unreadable/externally removed: report and move on.
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                skipped++;
                continue;
            }

            await StoreHashAsync(candidate.Item.MediaItemId, candidate.LiveLengthBytes, candidate.LiveLastWriteTimeUtc, shaHex, cancellationToken);
            hashed++;

            progress?.Report(new DuplicateScanProgress(hashed + reused, candidates.Count));
        }

        progress?.Report(new DuplicateScanProgress(candidates.Count, candidates.Count));

        var groups = await GroupByHashAsync(libraryId, cancellationToken);
        return new DuplicateScanResult(groups, hashed, reused, skipped);
    }

    /// <summary>Present, processable files whose size collides with another file's.</summary>
    internal async Task<List<Candidate>> LoadCandidatesAsync(long libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.display_path, m.file_name, m.directory_path, m.extension,
                   m.file_size_bytes, m.last_write_time_utc,
                   mm.date_taken_utc,
                   grid.relative_path,
                   ch.sha256_hex, ch.file_size_bytes, ch.last_write_time_utc
            FROM media_item m
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
            LEFT JOIN content_hash ch ON ch.media_item_id = m.id
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
              AND m.file_size_bytes IN (
                    SELECT file_size_bytes FROM media_item
                    WHERE library_id = $libraryId
                      AND status = 'Present'
                      AND UPPER(extension) IN (SELECT value FROM json_each($extensions))
                    GROUP BY file_size_bytes HAVING COUNT(*) > 1)
            ORDER BY m.file_size_bytes DESC, m.id;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$extensions", BuildExtensionJson());

        var candidates = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var item = new DuplicateItem(
                MediaItemId: reader.GetInt64(0),
                DisplayPath: reader.GetString(1),
                FileName: reader.GetString(2),
                DirectoryPath: reader.GetString(3),
                GridThumbnailRelativePath: reader.IsDBNull(8) ? null : reader.GetString(8).Replace('\\', '/'),
                DateTakenUtc: reader.IsDBNull(7) ? null : SqliteTime.Read(reader.GetString(7)),
                FileSizeBytes: reader.GetInt64(5),
                LastWriteTimeUtc: SqliteTime.Read(reader.GetString(6)));

            // A cached hash is fresh only when both staleness stamps match the LIVE
            // file — content may change outside the app between catalog rescans.
            string? cached = null;
            long liveLength = item.FileSizeBytes;
            DateTimeOffset liveMtime = item.LastWriteTimeUtc;
            if (!reader.IsDBNull(9))
            {
                var cachedSize = reader.GetInt64(10);
                var cachedMtime = SqliteTime.Read(reader.GetString(11));
                try
                {
                    var info = new FileInfo(item.DisplayPath);
                    if (info.Exists)
                    {
                        liveLength = info.Length;
                        liveMtime = info.LastWriteTimeUtc;
                        if (cachedSize == info.Length && cachedMtime.Equals(info.LastWriteTimeUtc))
                        {
                            cached = reader.GetString(9);
                        }
                    }
                }
                catch (IOException)
                {
                    // Unstatable file: drop the cache so stage 2 attempts a re-read.
                }
            }

            candidates.Add(new Candidate(item, cached, liveLength, liveMtime));
        }

        return candidates;
    }

    private async Task<IReadOnlyList<DuplicateGroup>> GroupByHashAsync(long libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ch.sha256_hex, ch.file_size_bytes,
                   m.id, m.display_path, m.file_name, m.directory_path,
                   m.file_size_bytes, m.last_write_time_utc,
                   mm.date_taken_utc,
                   grid.relative_path
            FROM content_hash ch
            JOIN media_item m ON m.id = ch.media_item_id
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
            WHERE m.library_id = $libraryId
              AND m.status = 'Present'
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
              AND ch.sha256_hex IN (
                    SELECT c2.sha256_hex FROM content_hash c2
                    JOIN media_item m2 ON m2.id = c2.media_item_id
                    WHERE m2.library_id = $libraryId
                      AND m2.status = 'Present'
                      AND UPPER(m2.extension) IN (SELECT value FROM json_each($extensions))
                    GROUP BY c2.sha256_hex HAVING COUNT(*) > 1)
            ORDER BY ch.file_size_bytes DESC, ch.sha256_hex, m.id;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$extensions", BuildExtensionJson());

        var groups = new List<DuplicateGroup>();
        string? currentSha = null;
        long groupSize = 0;
        List<DuplicateItem> members = [];

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var sha = reader.GetString(0);
            if (sha != currentSha)
            {
                if (members.Count > 0)
                {
                    groups.Add(new DuplicateGroup(currentSha!, groupSize, members));
                }

                currentSha = sha;
                groupSize = reader.GetInt64(1);
                members = [];
            }

            members.Add(new DuplicateItem(
                MediaItemId: reader.GetInt64(2),
                DisplayPath: reader.GetString(3),
                FileName: reader.GetString(4),
                DirectoryPath: reader.GetString(5),
                GridThumbnailRelativePath: reader.IsDBNull(9) ? null : reader.GetString(9).Replace('\\', '/'),
                DateTakenUtc: reader.IsDBNull(8) ? null : SqliteTime.Read(reader.GetString(8)),
                FileSizeBytes: reader.GetInt64(6),
                LastWriteTimeUtc: SqliteTime.Read(reader.GetString(7))));
        }

        if (members.Count > 0)
        {
            groups.Add(new DuplicateGroup(currentSha!, groupSize, members));
        }

        return groups;
    }

    private async Task StoreHashAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        string shaHex,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO content_hash (media_item_id, file_size_bytes, last_write_time_utc, sha256_hex, hashed_at_utc)
            VALUES ($id, $size, $mtime, $sha, $now)
            ON CONFLICT(media_item_id) DO UPDATE SET
                file_size_bytes = $size,
                last_write_time_utc = $mtime,
                sha256_hex = $sha,
                hashed_at_utc = $now;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);
        command.Parameters.AddWithValue("$size", fileSizeBytes);
        command.Parameters.AddWithValue("$mtime", SqliteTime.Write(lastWriteTimeUtc));
        command.Parameters.AddWithValue("$sha", shaHex);
        command.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string BuildExtensionJson() =>
        "[" + string.Join(",", ImageFormats.ProcessableExtensions.Select(e => "\"" + e.ToUpperInvariant() + "\"")) + "]";

    internal sealed record Candidate(
        DuplicateItem Item,
        string? CachedSha256Hex,
        long LiveLengthBytes,
        DateTimeOffset LiveLastWriteTimeUtc);
}
