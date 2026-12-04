namespace PictureOrganizer.Core.Entities;

public enum VisionSuggestionKind
{
    Caption,
    Tag,
}

public enum VisionSuggestionStatus
{
    Pending,

    /// <summary>Human approved; tags are mirrored into the real catalog on acceptance.</summary>
    Accepted,

    /// <summary>Human dismissed it.</summary>
    Rejected,

    /// <summary>Reserved: accepted with modified content (future milestone).</summary>
    Edited,
}

/// <summary>
/// One advisory AI output for a picture (ADR 0019): a caption or a tag suggestion.
/// Never authoritative — the approved tag catalog and metadata stay untouched until a
/// human decides. Originals are never modified by any of this.
/// </summary>
public sealed record VisionSuggestion(
    long Id,
    long MediaItemId,
    VisionSuggestionKind Kind,
    string Content,
    VisionSuggestionStatus Status,
    string ModelId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);
