using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Storage for advisory AI suggestions (ADR 0019). Pending rows are replaceable scratch
/// state; Accepted/Rejected rows are the human decision record. Nothing here writes to
/// the approved tag catalog — that mirroring is the caller's explicit, reviewed action.
/// </summary>
public interface IVisionSuggestionRepository
{
    /// <summary>
    /// Stores a fresh AI pass: removes this picture's still-pending rows, then inserts
    /// the caption (when present) and tags as Pending.
    /// </summary>
    Task ReplacePendingAsync(
        long mediaItemId,
        string? caption,
        IReadOnlyList<string> tags,
        string modelId,
        CancellationToken cancellationToken = default);

    /// <summary>All suggestions for one picture, pendings first, newest within a status first.</summary>
    Task<IReadOnlyList<VisionSuggestion>> GetForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>Marks one suggestion accepted or rejected; sets decided_at_utc. Throws when unknown.</summary>
    Task<VisionSuggestion> DecideAsync(long suggestionId, VisionSuggestionStatus decision, CancellationToken cancellationToken = default);

    /// <summary>The most recently accepted caption for a picture, or null.</summary>
    Task<string?> GetAcceptedCaptionAsync(long mediaItemId, CancellationToken cancellationToken = default);
}
