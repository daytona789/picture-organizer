using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Persistence for recognized persons and face associations.
/// Media items and original files are never modified.
/// </summary>
public interface IPersonRepository
{
    /// <summary>All person summaries ordered by name (case-insensitive).</summary>
    Task<IReadOnlyList<PersonSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default);

    /// <summary>Finds a single person by id, or null when not found.</summary>
    Task<Person?> FindByIdAsync(long personId, CancellationToken cancellationToken = default);

    /// <summary>Finds a person by name (case-insensitive), or null when not found.</summary>
    Task<Person?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Creates a person with the specified name.</summary>
    Task<Person> CreateAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Renames a person; throws when personId is unknown or newName is empty.</summary>
    Task RenameAsync(long personId, string newName, CancellationToken cancellationToken = default);

    /// <summary>Deletes a person and removes their face associations (faces remain detected but unassigned).</summary>
    Task DeleteAsync(long personId, CancellationToken cancellationToken = default);

    /// <summary>Assigns a detected face to a person (replaces any previous assignment).</summary>
    Task AssignFaceAsync(long personId, long faceId, CancellationToken cancellationToken = default);

    /// <summary>Unassigns a face from its person.</summary>
    Task UnassignFaceAsync(long faceId, CancellationToken cancellationToken = default);

    /// <summary>Merges source person into target person: reassigns all faces and deletes source person.</summary>
    Task MergePersonsAsync(long sourcePersonId, long targetPersonId, CancellationToken cancellationToken = default);

    /// <summary>Gets all detected faces for a specific media item.</summary>
    Task<IReadOnlyList<PersistedFace>> GetFacesForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a detected face (e.g. false positive). Cascades away embeddings and person assignments.</summary>
    Task DeleteFaceAsync(long faceId, CancellationToken cancellationToken = default);

    /// <summary>Replaces detected faces and embeddings for a media item.</summary>
    Task StoreFacesForMediaItemAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        IReadOnlyList<DetectedFace> faces,
        CancellationToken cancellationToken = default);
}
