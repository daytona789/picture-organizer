namespace PictureOrganizer.Core.Entities;

/// <summary>
/// A cluster or curated suggestion of photographs representing a trip, outing, event, or smart collection.
/// </summary>
public sealed record EventCluster(
    string SuggestedTitle,
    DateTimeOffset StartDateUtc,
    DateTimeOffset EndDateUtc,
    int PhotoCount,
    IReadOnlyList<long> MediaItemIds,
    long? CoverMediaItemId,
    string? CoverThumbnailRelativePath,
    string? Category = null,
    string? Subtitle = null,
    SmartAlbumCriteria? SmartCriteria = null);
