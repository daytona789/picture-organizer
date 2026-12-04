using PictureOrganizer.Core.Faces;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Scans cataloged photos to detect faces, extract embeddings, and cluster faces into persons (ADR 0021).
/// Only Present processable media items are indexed. Fail-soft when model pack is missing.
/// </summary>
public interface IFaceIndexer
{
    /// <summary>
    /// Detects faces, embeds them, and updates person clusters for the given library.
    /// Safe to call repeatedly: already-indexed photos with matching size/mtime are reused.
    /// </summary>
    Task<FaceIndexResult> IndexLibraryAsync(
        long libraryId,
        double clusterThreshold = FaceClusterer.DefaultThreshold,
        IProgress<FaceIndexProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs face indexing across all registered libraries.
    /// </summary>
    Task<FaceIndexResult> IndexAllAsync(
        double clusterThreshold = FaceClusterer.DefaultThreshold,
        IProgress<FaceIndexProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Live progress reporting during face indexing.</summary>
public sealed record FaceIndexProgress(
    int FilesProcessed,
    int FilesToProcess,
    int FacesFound,
    string? CurrentFileName = null);

/// <summary>Outcome of a face indexing and clustering run.</summary>
public sealed record FaceIndexResult(
    int FilesIndexed,
    int FilesReused,
    int FacesFound,
    int ClustersFormed,
    string? ModelUnavailableReason,
    bool IsCanceled = false)
{
    public bool ModelAvailable => ModelUnavailableReason is null;
}
