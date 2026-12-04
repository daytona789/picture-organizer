using System.IO;
using System.Numerics;
using ImageMagick;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Visual-similarity detection (ADR 0014). Stage 1 lists Present processable files
/// with any cached perceptual hash; stage 2 computes a versioned 64-bit dHash for
/// files without a fresh cache entry (decode failures count as skipped, never fatal);
/// stage 3 clusters all hashes with union-find within the threshold's Hamming distance.
/// Files are opened read-only. Nothing is modified or deleted.
/// </summary>
public sealed class SqliteSimilarityScanner(SqliteCatalogDatabase database) : ISimilarityScanner
{
    /// <summary>Bumped whenever the hash definition changes; old rows rehash automatically.</summary>
    internal const string AlgoVersion = "dhash-64-v1";

    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<SimilarityScanResult> ScanAsync(
        long libraryId,
        SimilarityThreshold threshold,
        IProgress<SimilarityScanProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var candidates = await LoadCandidatesAsync(libraryId, cancellationToken);

        var hashed = 0;
        var reused = 0;
        var skipped = 0;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (candidate.CachedHashHex is not null)
            {
                reused++;
                continue;
            }

            string? hashHex = await PerceptualHasher.ComputeAsync(candidate.Item.DisplayPath, cancellationToken);
            if (hashHex is null)
            {
                skipped++; // Undecodable or unreadable: report and move on.
                continue;
            }

            await StoreHashAsync(candidate.Item.MediaItemId, candidate.LiveLengthBytes, candidate.LiveLastWriteTimeUtc, hashHex, cancellationToken);
            hashed++;

            progress?.Report(new SimilarityScanProgress(hashed + reused, candidates.Count));
        }

        progress?.Report(new SimilarityScanProgress(candidates.Count, candidates.Count));

        var groups = await ClusterAsync(libraryId, threshold, cancellationToken);
        return new SimilarityScanResult(groups, hashed, reused, skipped);
    }

    /// <summary>Every Present processable file plus whatever cache entry it has.</summary>
    internal async Task<List<Candidate>> LoadCandidatesAsync(long libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.display_path, m.file_name, m.directory_path,
                   m.file_size_bytes, m.last_write_time_utc,
                   ph.algo_version, ph.hash_hex, ph.file_size_bytes, ph.last_write_time_utc
            FROM media_item m
            LEFT JOIN perceptual_hash ph ON ph.media_item_id = m.id
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
            ORDER BY m.id;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$extensions", BuildExtensionJson());

        var candidates = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var item = new SimilarityItem(
                MediaItemId: reader.GetInt64(0),
                FileName: reader.GetString(2),
                DisplayPath: reader.GetString(1),
                DirectoryPath: reader.GetString(3),
                GridThumbnailRelativePath: null,
                DateTakenUtc: null,
                FileSizeBytes: reader.GetInt64(4),
                LastWriteTimeUtc: SqliteTime.Read(reader.GetString(5)),
                WidthPx: null,
                HeightPx: null);

            // A cached hash is fresh only when the algorithm still matches AND both
            // staleness stamps match the LIVE file — content may change outside the
            // app between catalog rescans, and a changed definition must rehash.
            string? cached = null;
            long liveLength = item.FileSizeBytes;
            DateTimeOffset liveMtime = item.LastWriteTimeUtc;
            if (!reader.IsDBNull(6) && reader.GetString(6) == AlgoVersion)
            {
                var cachedSize = reader.GetInt64(8);
                var cachedMtime = SqliteTime.Read(reader.GetString(9));
                try
                {
                    var info = new FileInfo(item.DisplayPath);
                    if (info.Exists)
                    {
                        liveLength = info.Length;
                        liveMtime = info.LastWriteTimeUtc;
                        if (cachedSize == info.Length && cachedMtime.Equals(info.LastWriteTimeUtc))
                        {
                            cached = reader.GetString(7);
                        }
                    }
                }
                catch (IOException)
                {
                    // Unstatable file: drop the cache so stage 2 attempts a decode.
                }
            }

            candidates.Add(new Candidate(item, cached, liveLength, liveMtime));
        }

        return candidates;
    }

    /// <summary>
    /// Union-find over every pair of hashes within the threshold. O(N²) popcount
    /// comparisons on in-memory ulongs — fine to tens of thousands of pictures
    /// (documented revisit condition in ADR 0014).
    /// </summary>
    internal async Task<IReadOnlyList<SimilarityGroup>> ClusterAsync(
        long libraryId,
        SimilarityThreshold threshold,
        CancellationToken cancellationToken)
    {
        var entries = await LoadFreshEntriesAsync(libraryId, cancellationToken);

        var parent = Enumerable.Range(0, entries.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        void Union(int a, int b) => parent[Find(a)] = Find(b);

        for (var i = 0; i < entries.Count; i++)
        {
            for (var j = i + 1; j < entries.Count; j++)
            {
                if (BitOperations.PopCount(entries[i].Hash ^ entries[j].Hash) <= (int)threshold)
                {
                    Union(i, j);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        var membersByRoot = new Dictionary<int, List<(Entry Entry, ulong Hash)>>();
        for (var i = 0; i < entries.Count; i++)
        {
            var root = Find(i);
            if (!membersByRoot.TryGetValue(root, out var bucket))
            {
                bucket = [];
                membersByRoot[root] = bucket;
            }

            bucket.Add((entries[i], entries[i].Hash));
        }

        var groups = new List<SimilarityGroup>();
        foreach (var bucket in membersByRoot.Values)
        {
            if (bucket.Count < 2)
            {
                continue; // Singletons are not review-worthy.
            }

            var items = bucket
                .Select(member => member.Entry.Item with { })
                .OrderByDescending(item => item.PixelCount ?? -1) // Largest version first…
                .ThenByDescending(item => item.FileSizeBytes)
                .ThenByDescending(item => item.MediaItemId)
                .ToList(); // …deterministic tie-breaks.

            groups.Add(new SimilarityGroup(items));
        }

        return groups.OrderByDescending(group => group.RedundantBytes)
            .ThenBy(group => group.Items[0].MediaItemId)
            .ToList();
    }

    /// <summary>Fresh-cache rows joined back to their items, enriched for display.</summary>
    private async Task<List<Entry>> LoadFreshEntriesAsync(long libraryId, CancellationToken cancellationToken)
    {
        // Enrich from stage-1 data instead of re-statting: reuse candidate metadata.
        // Thumbnails/dates come from the same joins as duplicate grouping so member
        // cards show identical detail quality.
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ph.hash_hex,
                   m.id, m.display_path, m.file_name, m.directory_path,
                   m.file_size_bytes, m.last_write_time_utc,
                   mm.date_taken_utc, mm.width_px, mm.height_px,
                   grid.relative_path
            FROM perceptual_hash ph
            JOIN media_item m ON m.id = ph.media_item_id
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
            WHERE ph.algo_version = $algo
              AND m.library_id = $libraryId
              AND m.status = 'Present'
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions));
            """;
        command.Parameters.AddWithValue("$algo", AlgoVersion);
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$extensions", BuildExtensionJson());

        var entries = new List<Entry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var hash = Convert.ToUInt64(reader.GetString(0), fromBase: 16);
            var item = new SimilarityItem(
                MediaItemId: reader.GetInt64(1),
                FileName: reader.GetString(3),
                DisplayPath: reader.GetString(2),
                DirectoryPath: reader.GetString(4),
                GridThumbnailRelativePath: reader.IsDBNull(10) ? null : reader.GetString(10).Replace('\\', '/'),
                DateTakenUtc: reader.IsDBNull(7) ? null : SqliteTime.Read(reader.GetString(7)),
                FileSizeBytes: reader.GetInt64(5),
                LastWriteTimeUtc: SqliteTime.Read(reader.GetString(6)),
                WidthPx: reader.IsDBNull(8) ? null : reader.GetInt32(8),
                HeightPx: reader.IsDBNull(9) ? null : reader.GetInt32(9));

            entries.Add(new Entry(item, hash));
        }

        return entries;
    }

    private async Task StoreHashAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        string hashHex,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO perceptual_hash (media_item_id, algo_version, hash_hex, file_size_bytes, last_write_time_utc, hashed_at_utc)
            VALUES ($id, $algo, $hash, $size, $mtime, $now)
            ON CONFLICT(media_item_id) DO UPDATE SET
                algo_version = $algo,
                hash_hex = $hash,
                file_size_bytes = $size,
                last_write_time_utc = $mtime,
                hashed_at_utc = $now;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);
        command.Parameters.AddWithValue("$algo", AlgoVersion);
        command.Parameters.AddWithValue("$hash", hashHex);
        command.Parameters.AddWithValue("$size", fileSizeBytes);
        command.Parameters.AddWithValue("$mtime", SqliteTime.Write(lastWriteTimeUtc));
        command.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string BuildExtensionJson() =>
        "[" + string.Join(",", ImageFormats.ProcessableExtensions.Select(e => "\"" + e.ToUpperInvariant() + "\"")) + "]";

    internal sealed record Candidate(
        SimilarityItem Item,
        string? CachedHashHex,
        long LiveLengthBytes,
        DateTimeOffset LiveLastWriteTimeUtc);

    private sealed record Entry(SimilarityItem Item, ulong Hash);
}

/// <summary>
/// 64-bit difference hash (dHash), algorithm version "dhash-64-v1": decode, auto-orient
/// (bakes EXIF rotation so rotated copies match), resize to 9x8 grayscale, then one bit
/// per horizontal neighbor pair where left pixel is brighter than right. Resizing makes
/// the hash size-invariant; JPEG requantization noise lands within a few bits.
/// </summary>
internal static class PerceptualHasher
{
    public const int ResizeWidth = 9;
    public const int ResizeHeight = 8;

    /// <summary>Returns 16 uppercase hex characters, or null when undecodable/unreadable.</summary>
    public static async Task<string?> ComputeAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var image = new MagickImage();
            await image.ReadAsync(path, cancellationToken);
            image.AutoOrient();
            image.Resize(new MagickGeometry(ResizeWidth, ResizeHeight)
            {
                Greater = true, // Never upscale small sources.
                FillArea = true, // Area-average resampling: stable across sizes.
            });
            image.Grayscale(PixelIntensityMethod.Average);
            image.Strip();

            var pixels = image.GetPixels();
            var span = pixels.ToArray() ?? [];
            var channels = checked((int)pixels.Channels);

            static int Luma(byte[] buffer, int x, int y, int channels)
            {
                var offset = (y * ResizeWidth * channels) + (x * channels);
                return buffer[offset]; // Already grayscaled: R==G==B, channel 0 suffices.
            }

            ulong hash = 0;
            var bit = 0;
            for (var y = 0; y < ResizeHeight; y++)
            {
                for (var x = 0; x < ResizeWidth - 1; x++)
                {
                    if (Luma(span, x, y, channels) > Luma(span, x + 1, y, channels))
                    {
                        hash |= 1UL << bit;
                    }

                    bit++;
                }
            }

            return hash.ToString("X16");
        }
        catch (MagickException)
        {
            return null; // Corrupt/unsupported file.
        }
        catch (IOException)
        {
            return null; // Vanished or unreadable between listing and hashing.
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
