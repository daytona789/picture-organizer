using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Persistence for albums: named logical collections referencing media items in place.
/// Item contents are projected through IGalleryQuery; this contract is organizational only.
/// </summary>
public interface IAlbumRepository
{
    /// <summary>All albums with item counts, ordered by name (case-insensitive).</summary>
    Task<IReadOnlyList<AlbumSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates an album; throws DuplicateEntityException when the name exists (case-insensitive).</summary>
    Task<Album> CreateAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Deletes an album and its membership rows (cascade). Files are untouched. Throws when unknown.</summary>
    Task DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Adds an item; throws DuplicateEntityException when already a member, InvalidOperationException for unknown ids.</summary>
    Task AddItemAsync(long albumId, long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>Adds multiple items to an album atomically, skipping items already present in the album (ADR 0051).</summary>
    Task<BulkWriteResult> AddItemsAsync(long albumId, IReadOnlyList<long> mediaItemIds, CancellationToken cancellationToken = default);

    /// <summary>Removes one member. Throws when not a member.</summary>
    Task RemoveItemAsync(long albumId, long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>Creates an album and adds all specified media items atomically.</summary>
    Task<Album> CreateWithItemsAsync(string name, IReadOnlyList<long> mediaItemIds, CancellationToken cancellationToken = default);

    /// <summary>Creates a dynamic smart album evaluated on-the-fly by criteria rules.</summary>
    Task<Album> CreateSmartAlbumAsync(string name, SmartAlbumCriteria criteria, CancellationToken cancellationToken = default);

    /// <summary>Finds an album by its primary key, or null if not found.</summary>
    Task<Album?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Finds an album by its name (case-insensitive), or null if not found.</summary>
    Task<Album?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Scans cataloged present media items and groups subfolders (including Google Photos Takeout
    /// album folders with or without <c>metadata.json</c>) into logical albums in place.
    /// </summary>
    Task<FolderAlbumImportResult> ImportFolderAlbumsAsync(long? libraryId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new FolderAlbumImportResult(0, 0, 0));
}

/// <summary>
/// Summary of a folder-to-album import pass.
/// </summary>
public sealed record FolderAlbumImportResult(
    int AlbumsCreated,
    int AlbumsUpdated,
    int PhotosLinked);

