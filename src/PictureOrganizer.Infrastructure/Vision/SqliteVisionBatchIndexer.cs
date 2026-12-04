using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Vision;

/// <summary>
/// Incremental library-wide AI vision batch indexer (ADR 0030).
/// Analyzes un-analyzed photos using the local vision assistant and stores advisory
/// Pending suggestions. Reuses photos that already have suggestions in vision_suggestion.
/// Originals are never modified.
/// </summary>
public sealed class SqliteVisionBatchIndexer : IVisionBatchIndexer
{
    private readonly SqliteCatalogDatabase _database;
    private readonly ILocalVisionAssistant _visionAssistant;
    private readonly IVisionSuggestionRepository _visionSuggestions;
    private readonly ILogger<SqliteVisionBatchIndexer> _logger;

    public SqliteVisionBatchIndexer(
        SqliteCatalogDatabase database,
        ILocalVisionAssistant visionAssistant,
        IVisionSuggestionRepository visionSuggestions,
        ILogger<SqliteVisionBatchIndexer>? logger = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _visionAssistant = visionAssistant ?? throw new ArgumentNullException(nameof(visionAssistant));
        _visionSuggestions = visionSuggestions ?? throw new ArgumentNullException(nameof(visionSuggestions));
        _logger = logger ?? NullLogger<SqliteVisionBatchIndexer>.Instance;
    }

    public async Task<VisionBatchResult> ProcessLibraryAsync(
        long libraryId,
        IProgress<VisionBatchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? pauseWait = null)
    {
        var info = EnsureModelSelectedOrDescribe();
        if (!info.IsAvailable)
        {
            return new VisionBatchResult(0, 0, 0, info.UnavailableReason ?? "Local vision AI is not available.");
        }

        var candidates = await LoadCandidatesAsync(libraryId, cancellationToken);
        return await ProcessCandidatesAsync(candidates, info.SelectedModelId ?? "unknown", progress, cancellationToken, pauseWait);
    }

    public async Task<VisionBatchResult> ProcessAllAsync(
        IProgress<VisionBatchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? pauseWait = null)
    {
        var info = EnsureModelSelectedOrDescribe();
        if (!info.IsAvailable)
        {
            return new VisionBatchResult(0, 0, 0, info.UnavailableReason ?? "Local vision AI is not available.");
        }

        var candidates = await LoadCandidatesAsync(null, cancellationToken);
        return await ProcessCandidatesAsync(candidates, info.SelectedModelId ?? "unknown", progress, cancellationToken, pauseWait);
    }

    private VisionServiceInfo EnsureModelSelectedOrDescribe()
    {
        var info = _visionAssistant.Describe();
        if (!info.IsAvailable && info.ModelIds.Count > 0 && string.IsNullOrWhiteSpace(info.SelectedModelId))
        {
            var autoModel = LmStudioVisionClient.PickDefaultVisionModel(info.ModelIds);
            if (!string.IsNullOrWhiteSpace(autoModel))
            {
                _visionAssistant.SelectModel(autoModel);
                info = _visionAssistant.Describe();
            }
        }

        return info;
    }

    private async Task<VisionBatchResult> ProcessCandidatesAsync(
        List<Candidate> candidates,
        string modelId,
        IProgress<VisionBatchProgress>? progress,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task>? pauseWait = null)
    {
        var indexed = 0;
        var reused = 0;
        var suggestionsCreated = 0;
        var processed = 0;
        var total = candidates.Count;

        foreach (var c in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (pauseWait is not null)
            {
                await pauseWait(cancellationToken);
            }

            processed++;

            if (c.HasSuggestions)
            {
                reused++;
                progress?.Report(new VisionBatchProgress(processed, total, suggestionsCreated));
                continue;
            }

            var extension = Path.GetExtension(c.DisplayPath);
            if (!File.Exists(c.DisplayPath) || !ImageFormats.IsProcessable(extension))
            {
                progress?.Report(new VisionBatchProgress(processed, total, suggestionsCreated));
                continue;
            }

            var result = await _visionAssistant.AnalyzeImageAsync(c.DisplayPath, cancellationToken);
            if (result.Success)
            {
                await _visionSuggestions.ReplacePendingAsync(
                    c.Id,
                    result.Caption,
                    result.TagSuggestions,
                    modelId,
                    cancellationToken);

                indexed++;
                var created = (string.IsNullOrWhiteSpace(result.Caption) ? 0 : 1) + result.TagSuggestions.Count;
                suggestionsCreated += created;
            }
            else
            {
                _logger.LogWarning("AI vision analysis failed for '{Path}': {Error}", c.DisplayPath, result.Error);

                // If the assistant became unavailable mid-batch, fail early rather than looping through all candidates.
                var check = _visionAssistant.Describe();
                if (!check.IsAvailable)
                {
                    return new VisionBatchResult(
                        indexed,
                        reused,
                        suggestionsCreated,
                        check.UnavailableReason ?? "Vision assistant became unavailable during batch processing.");
                }
            }

            progress?.Report(new VisionBatchProgress(processed, total, suggestionsCreated));
        }

        return new VisionBatchResult(indexed, reused, suggestionsCreated, null);
    }

    private async Task<List<Candidate>> LoadCandidatesAsync(long? libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();

        var sql = """
            SELECT m.id, m.display_path,
                   EXISTS(SELECT 1 FROM vision_suggestion vs WHERE vs.media_item_id = m.id) AS has_suggestions
            FROM media_item m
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
            var displayPath = reader.GetString(1);
            var hasSuggestions = reader.GetInt64(2) == 1;

            list.Add(new Candidate(id, displayPath, hasSuggestions));
        }

        return list;
    }

    private sealed record Candidate(long Id, string DisplayPath, bool HasSuggestions);
}
