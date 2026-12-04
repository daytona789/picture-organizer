using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence for extracted image metadata (1:1 with media_item).</summary>
public interface IMediaMetadataRepository
{
    /// <summary>Inserts or overwrites the row for the item the metadata belongs to.</summary>
    Task UpsertAsync(MediaMetadata metadata, CancellationToken cancellationToken = default);

    Task<MediaMetadata?> FindForItemAsync(long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recovers capture dates from filenames for items whose recorded date taken matches the filesystem
    /// modification timestamp or appears out of sync with filename, updating media_metadata.date_taken_utc.
    /// Returns the number of updated records.
    /// </summary>
    Task<int> RecoverDatesFromFilenamesAsync(long? libraryId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a dictionary of media_item_id -> (source_file_size_bytes, source_last_write_time_utc)
    /// for all metadata rows in the given library in a single query.
    /// </summary>
    Task<IReadOnlyDictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>> GetFileStampsForLibraryAsync(
        long libraryId,
        CancellationToken cancellationToken = default);
}
