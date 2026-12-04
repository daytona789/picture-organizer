using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence for tags and their many-to-many assignment to media items.</summary>
public interface ITagRepository
{
    /// <summary>All tags, ordered by name (case-insensitive).</summary>
    Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates a tag; throws DuplicateEntityException when the name exists (case-insensitive).</summary>
    Task<Tag> CreateAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Finds a tag by its name (case-insensitive), or null if not found.</summary>
    Task<Tag?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Deletes a tag; membership rows cascade away. Throws when unknown.</summary>
    Task DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Assigns a tag to an item; throws DuplicateEntityException when already assigned.</summary>
    Task AssignToMediaItemAsync(long mediaItemId, long tagId, CancellationToken cancellationToken = default);

    /// <summary>Assigns a tag to multiple media items atomically, skipping items that already have the tag (ADR 0051).</summary>
    Task<BulkWriteResult> AssignToMediaItemsAsync(IReadOnlyList<long> mediaItemIds, long tagId, CancellationToken cancellationToken = default);

    /// <summary>Removes one assignment. Throws when not assigned.</summary>
    Task RemoveFromMediaItemAsync(long mediaItemId, long tagId, CancellationToken cancellationToken = default);

    /// <summary>Tags currently assigned to one item, ordered by name.</summary>
    Task<IReadOnlyList<Tag>> GetForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default);
}
