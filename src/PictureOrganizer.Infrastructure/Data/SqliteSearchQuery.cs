using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// FTS5-backed structured search (ADR 0012) plus meaning-based semantic search over
/// indexed CLIP embeddings (ADR 0017). The FTS index is an external-content table kept
/// in sync by migration-0007 triggers, so this class only reads. User text is tokenized
/// and quoted per term: FTS5 query syntax (AND/OR/NEAR/column filters) is never
/// interpreted, which keeps the feature safe against malformed input by design.
/// </summary>
public sealed class SqliteSearchQuery(SqliteCatalogDatabase database, IImageTextEmbedder? embedder = null) : ISearchQuery
{
    /// <summary>Cosines below this are treated as unrelated; tuned for CLIP ViT-B/32.</summary>
    internal const double MinimumSimilarity = 0.2;

    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly IImageTextEmbedder? _embedder = embedder;

    public async Task<GalleryPageResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Limit);

        if (!string.IsNullOrWhiteSpace(request.SemanticText))
        {
            return await SemanticSearchAsync(request, cancellationToken);
        }

        var matchExpression = BuildMatchExpression(request.Query);

        await using var connection = _database.OpenConnection();

        var total = await CountAsync(connection, request, matchExpression, cancellationToken);
        if (total == 0)
        {
            return new GalleryPageResult([], 0, false);
        }

        var entries = new List<GalleryEntry>(Math.Min(request.Limit, total));
        using (var command = connection.CreateCommand())
        {
            // FTS5 requires MATCH as a top-level AND conjunct, so the clause is added
            // only when there is something to match (never inside an OR).
            var sql = """
                SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                       mm.date_taken_utc, mm.width_px, mm.height_px,
                       COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                       mm.gps_latitude, mm.gps_longitude,
                       mm.duration_seconds,
                       grid.relative_path,
                       m.favorite, m.rating
                FROM media_item m
                LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
                LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
                WHERE m.status = 'Present'
                  AND m.library_id = $libraryId
                  AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
                  AND ($favoritesOnly = 0 OR m.favorite = 1)
                  AND ($minRating IS NULL OR m.rating >= $minRating)
                  AND ($tagId IS NULL OR EXISTS (
                        SELECT 1 FROM media_tag mt WHERE mt.media_item_id = m.id AND mt.tag_id = $tagId))
                """.TrimEnd();
            if (matchExpression.Length > 0)
            {
                sql += "\n  AND (m.id IN (SELECT rowid FROM media_fts WHERE media_fts MATCH $match) OR m.id IN (SELECT rowid FROM ocr_fts WHERE ocr_fts MATCH $match))";
            }

            sql += "\nORDER BY m.capture_date_utc DESC, m.id DESC\nLIMIT $limit OFFSET $offset;";
            command.CommandText = sql;
            command.Parameters.AddWithValue("$libraryId", request.LibraryId);
            command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
            command.Parameters.AddWithValue("$favoritesOnly", request.FavoritesOnly ? 1 : 0);
            command.Parameters.AddWithValue("$minRating", (object?)request.MinRating ?? DBNull.Value);
            command.Parameters.AddWithValue("$tagId", (object?)request.TagId ?? DBNull.Value);
            if (matchExpression.Length > 0)
            {
                command.Parameters.AddWithValue("$match", matchExpression);
            }
            command.Parameters.AddWithValue("$limit", request.Limit);
            command.Parameters.AddWithValue("$offset", request.Offset);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(SqliteGalleryQuery.ReadEntry(reader));
            }
        }

        var hasMore = request.Offset + entries.Count < total;
        return new GalleryPageResult(entries, total, hasMore);
    }

    /// <summary>
    /// Meaning-based search (ADR 0017): embed the query once, then one streaming pass
    /// over the library's indexed vectors computes cosine similarity; matches above the
    /// floor are paged best-first with deterministic id tie-breaks. Structured filters
    /// apply in SQL before any similarity math. Missing model or empty index yields an
    /// empty result rather than failure — the view model surfaces setup guidance.
    /// </summary>
    internal async Task<GalleryPageResult> SemanticSearchAsync(
        SearchRequest request,
        CancellationToken cancellationToken)
    {
        if (_embedder is null || string.IsNullOrWhiteSpace(request.SemanticText))
        {
            return new GalleryPageResult([], 0, false);
        }

        var embedded = await _embedder.EmbedTextAsync(request.SemanticText, cancellationToken);
        if (!embedded.Success || embedded.Vector is null)
        {
            return new GalleryPageResult([], 0, false);
        }

        var reference = embedded.Vector;

        await using var connection = _database.OpenConnection();

        var scored = new List<(long Id, double Similarity)>(64);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT ie.media_item_id, ie.vector
                FROM image_embedding ie
                JOIN media_item m ON m.id = ie.media_item_id
                WHERE ie.algo_version = $algo
                  AND m.status = 'Present'
                  AND m.library_id = $libraryId
                  AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
                  AND ($favoritesOnly = 0 OR m.favorite = 1)
                  AND ($minRating IS NULL OR m.rating >= $minRating)
                  AND ($tagId IS NULL OR EXISTS (
                        SELECT 1 FROM media_tag mt WHERE mt.media_item_id = m.id AND mt.tag_id = $tagId))
                ORDER BY m.id;
                """.TrimEnd();
            command.Parameters.AddWithValue("$algo", SqliteSemanticIndexer.AlgoVersion);
            command.Parameters.AddWithValue("$libraryId", request.LibraryId);
            command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
            command.Parameters.AddWithValue("$favoritesOnly", request.FavoritesOnly ? 1 : 0);
            command.Parameters.AddWithValue("$minRating", (object?)request.MinRating ?? DBNull.Value);
            command.Parameters.AddWithValue("$tagId", (object?)request.TagId ?? DBNull.Value);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var vectorBytes = (byte[])reader.GetValue(1);
                var vector = EmbeddingCodec.FromBlob(vectorBytes);
                var similarity = reference.CosineSimilarity(new EmbeddingVector(vector));
                if (similarity >= MinimumSimilarity)
                {
                    scored.Add((reader.GetInt64(0), similarity));
                }
            }
        }

        scored.Sort(static (left, right) =>
        {
            var bySimilarity = right.Similarity.CompareTo(left.Similarity);
            return bySimilarity != 0 ? bySimilarity : right.Id.CompareTo(left.Id);
        });

        var total = scored.Count;
        var page = scored.Skip(request.Offset).Take(request.Limit).ToList();
        if (page.Count == 0)
        {
            return new GalleryPageResult([], total, false);
        }

        var entriesById = await LoadEntriesByIdAsync(connection, request.LibraryId, page, cancellationToken);
        var orderedEntries = new List<GalleryEntry>(page.Count);
        foreach (var (id, _) in page)
        {
            if (entriesById.TryGetValue(id, out var entry))
            {
                orderedEntries.Add(entry);
            }
        }

        return new GalleryPageResult(orderedEntries, total, request.Offset + orderedEntries.Count < total);
    }

    /// <summary>Gallery projections for one ranked page; keyed by id for reordering.</summary>
    private async Task<Dictionary<long, GalleryEntry>> LoadEntriesByIdAsync(
        SqliteConnection connection,
        long libraryId,
        List<(long Id, double Similarity)> page,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        var sql = """
            SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                   mm.date_taken_utc, mm.width_px, mm.height_px,
                   COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                   mm.gps_latitude, mm.gps_longitude,
                   mm.duration_seconds,
                   grid.relative_path,
                   m.favorite, m.rating
            FROM media_item m
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
            WHERE m.id IN (
            """.TrimEnd();
        for (var i = 0; i < page.Count; i++)
        {
            sql += i == 0 ? $"$id{i}" : $", $id{i}";
        }

        sql += ")";
        command.CommandText = sql;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        for (var i = 0; i < page.Count; i++)
        {
            command.Parameters.AddWithValue($"$id{i}", page[i].Id);
        }

        var byId = new Dictionary<long, GalleryEntry>(page.Count);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var entry = SqliteGalleryQuery.ReadEntry(reader);
            byId[entry.MediaItemId] = entry;
        }

        return byId;
    }

    private static async Task<int> CountAsync(
        SqliteConnection connection,
        SearchRequest request,
        string matchExpression,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        var sql = """
            SELECT COUNT(*)
            FROM media_item m
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
              AND ($favoritesOnly = 0 OR m.favorite = 1)
              AND ($minRating IS NULL OR m.rating >= $minRating)
              AND ($tagId IS NULL OR EXISTS (
                    SELECT 1 FROM media_tag mt WHERE mt.media_item_id = m.id AND mt.tag_id = $tagId))
            """.TrimEnd();
        if (matchExpression.Length > 0)
        {
            sql += "\n  AND (m.id IN (SELECT rowid FROM media_fts WHERE media_fts MATCH $match) OR m.id IN (SELECT rowid FROM ocr_fts WHERE ocr_fts MATCH $match))";
        }

        sql += ";";
        command.CommandText = sql;
        command.Parameters.AddWithValue("$libraryId", request.LibraryId);
        command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
        command.Parameters.AddWithValue("$favoritesOnly", request.FavoritesOnly ? 1 : 0);
        command.Parameters.AddWithValue("$minRating", (object?)request.MinRating ?? DBNull.Value);
        command.Parameters.AddWithValue("$tagId", (object?)request.TagId ?? DBNull.Value);
        if (matchExpression.Length > 0)
        {
            command.Parameters.AddWithValue("$match", matchExpression);
        }

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    /// <summary>
    /// Converts user text into a safe MATCH expression: each whitespace-separated token
    /// becomes a quoted prefix phrase (internal quotes doubled, trailing * for word-start
    /// matching so "japan" finds "Japan2024"). Tokens without any letter or digit are
    /// dropped — they could never match a tokenized FTS index anyway.
    /// </summary>
    internal static string BuildMatchExpression(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return string.Empty;
        }

        var phrases = query.Split(WhitespaceSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Any(char.IsLetterOrDigit))
            .Select(token => "\"" + token.Replace("\"", "\"\"") + "\"*");
        return string.Join(" ", phrases);
    }

    private static readonly char[] WhitespaceSeparator = [' ', '\t', '\r', '\n'];

    /// <summary>Serializes the processable set for SQLite's json_each; one source of truth.</summary>
    internal static string BuildExtensionJson() =>
        "[" + string.Join(",", ImageFormats.ProcessableExtensions.Select(e => "\"" + e.ToUpperInvariant() + "\"")) + "]";
}
