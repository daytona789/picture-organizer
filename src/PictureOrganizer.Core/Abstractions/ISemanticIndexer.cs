namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Incrementally builds the semantic-search embedding index for one library (ADR 0017).
/// Only Present processable images lacking a fresh embedding (version + size/mtime vs
/// the live file) are embedded; everything else reuses cached vectors. Strictly
/// additive catalog work — original files are opened read-only, never modified.
/// </summary>
public interface ISemanticIndexer
{
    /// <summary>
    /// Brings the library's embeddings up to date. Safe to call repeatedly: an already
    /// complete index finishes almost instantly. When no model pack is installed this
    /// returns an unavailable result instead of throwing.
    /// </summary>
    Task<SemanticIndexResult> IndexAsync(
        long libraryId,
        IProgress<SemanticIndexProgress>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>Cumulative indexing progress for one run.</summary>
public sealed record SemanticIndexProgress(int FilesProcessed, int FilesToProcess);

/// <summary>Outcome of one indexing run.</summary>
public sealed record SemanticIndexResult(
    int Indexed,

    /// <summary>Files whose cached embedding was reused because version+size+mtime matched.</summary>
    int Reused,

    /// <summary>Present candidates that could not be embedded (undecodable/unreadable).</summary>
    int Skipped,

    /// <summary>Null when the model was available; plain-language reason otherwise.</summary>
    string? ModelUnavailableReason)
{
    public bool ModelAvailable => ModelUnavailableReason is null;
}
