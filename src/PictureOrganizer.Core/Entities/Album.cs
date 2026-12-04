namespace PictureOrganizer.Core.Entities;

/// <summary>A user-defined label assignable to any number of media items (N:M).</summary>
public sealed record Tag(
    long Id,
    string Name,
    DateTimeOffset CreatedAtUtc);

/// <summary>A logical collection of media items; files are never copied or moved.</summary>
public sealed record Album(
    long Id,
    string Name,
    DateTimeOffset CreatedAtUtc,
    bool IsSmart = false,
    string? CriteriaJson = null);

/// <summary>Listing projection for the albums page.</summary>
public sealed record AlbumSummary(
    long Id,
    string Name,
    int ItemCount,
    bool IsSmart = false,
    string? CriteriaJson = null);
