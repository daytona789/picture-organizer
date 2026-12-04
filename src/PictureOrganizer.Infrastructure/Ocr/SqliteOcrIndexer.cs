using System.IO;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Ocr;

/// <summary>
/// Incremental library-wide OCR indexer (ADR 0024).
/// Only extracts text for Present media items whose size/mtime has changed since last extraction.
/// </summary>
public sealed class SqliteOcrIndexer : IOcrIndexer
{
    private readonly SqliteCatalogDatabase _database;
    private readonly IOcrExtractor _ocrExtractor;
    private readonly IOcrRepository _ocrRepository;

    public SqliteOcrIndexer(
        SqliteCatalogDatabase database,
        IOcrExtractor ocrExtractor,
        IOcrRepository ocrRepository)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _ocrExtractor = ocrExtractor ?? throw new ArgumentNullException(nameof(ocrExtractor));
        _ocrRepository = ocrRepository ?? throw new ArgumentNullException(nameof(ocrRepository));
    }

    public async Task<OcrIndexResult> IndexLibraryAsync(
        long libraryId,
        IProgress<OcrIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = _ocrExtractor.Describe();
        if (!info.IsAvailable)
        {
            return new OcrIndexResult(0, 0, 0, info.UnavailableReason ?? "OCR model pack not available.");
        }

        var candidates = await LoadCandidatesAsync(libraryId, cancellationToken);
        return await ProcessCandidatesAsync(candidates, progress, cancellationToken);
    }

    public async Task<OcrIndexResult> IndexAllAsync(
        IProgress<OcrIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = _ocrExtractor.Describe();
        if (!info.IsAvailable)
        {
            return new OcrIndexResult(0, 0, 0, info.UnavailableReason ?? "OCR model pack not available.");
        }

        var candidates = await LoadCandidatesAsync(null, cancellationToken);
        return await ProcessCandidatesAsync(candidates, progress, cancellationToken);
    }

    private async Task<OcrIndexResult> ProcessCandidatesAsync(
        List<Candidate> candidates,
        IProgress<OcrIndexProgress>? progress,
        CancellationToken cancellationToken)
    {
        var indexed = 0;
        var reused = 0;
        var textsExtracted = 0;
        var processed = 0;
        var total = candidates.Count;

        foreach (var c in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            if (c.HasFreshOcr)
            {
                reused++;
                if (c.HasExtractedText)
                {
                    textsExtracted++;
                }

                progress?.Report(new OcrIndexProgress(processed, total, textsExtracted));
                continue;
            }

            if (!File.Exists(c.DisplayPath))
            {
                progress?.Report(new OcrIndexProgress(processed, total, textsExtracted));
                continue;
            }

            var fileInfo = new FileInfo(c.DisplayPath);
            var result = await _ocrExtractor.ExtractTextAsync(c.DisplayPath, cancellationToken);
            if (result.Success)
            {
                var wordCount = result.Lines.Sum(l => l.Words.Count);
                await _ocrRepository.StoreAsync(
                    c.Id,
                    result.FullText,
                    result.Lines.Count,
                    wordCount,
                    fileInfo.Length,
                    fileInfo.LastWriteTimeUtc,
                    cancellationToken);

                indexed++;
                if (!string.IsNullOrWhiteSpace(result.FullText))
                {
                    textsExtracted++;
                }
            }

            progress?.Report(new OcrIndexProgress(processed, total, textsExtracted));
        }

        return new OcrIndexResult(indexed, reused, textsExtracted, null);
    }

    private async Task<List<Candidate>> LoadCandidatesAsync(long? libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();

        var sql = """
            SELECT m.id, m.display_path, m.file_size_bytes, m.last_write_time_utc,
                   o.source_file_size_bytes, o.source_last_write_time_utc, o.full_text
            FROM media_item m
            LEFT JOIN ocr_result o ON o.media_item_id = m.id
            WHERE m.status = 'Present'
            """;

        if (libraryId.HasValue)
        {
            sql += " AND m.library_id = $libId";
            command.Parameters.AddWithValue("$libId", libraryId.Value);
        }

        sql += " ORDER BY m.id;";
        command.CommandText = sql;

        var list = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            var path = reader.GetString(1);
            var size = reader.GetInt64(2);
            var mtime = reader.GetString(3);

            var ocrSize = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4);
            var ocrMtime = reader.IsDBNull(5) ? null : reader.GetString(5);
            var fullText = reader.IsDBNull(6) ? null : reader.GetString(6);

            var isFresh = ocrSize == size && string.Equals(ocrMtime, mtime, StringComparison.Ordinal);
            var hasText = isFresh && !string.IsNullOrWhiteSpace(fullText);

            list.Add(new Candidate(id, path, size, mtime, isFresh, hasText));
        }

        return list;
    }

    private sealed record Candidate(
        long Id,
        string DisplayPath,
        long FileSize,
        string LastWriteTimeUtc,
        bool HasFreshOcr,
        bool HasExtractedText);
}
