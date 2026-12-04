using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// High-level engine for generating intelligent auto-suggested albums:
/// trips, outings, people highlights, best-of-year collections, and seasonal highlights.
/// </summary>
public interface IAlbumSuggestionService
{
    /// <summary>
    /// Generates intelligent album suggestions across libraries or for a specific library.
    /// </summary>
    Task<IReadOnlyList<EventCluster>> GenerateSuggestionsAsync(
        long? libraryId = null,
        TimeSpan? maxGap = null,
        int minPhotosPerEvent = 5,
        CancellationToken cancellationToken = default);
}
