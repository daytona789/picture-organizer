using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence contract for library roots. Implementations use explicit parameterized SQL.</summary>
public interface ILibraryRepository
{
    /// <summary>Inserts a new library and returns it with its assigned id.</summary>
    Task<Library> CreateAsync(Library library, CancellationToken cancellationToken = default);

    Task<Library?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Library?> FindByNormalizedRootPathAsync(string normalizedRootPath, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Library>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the library and all its catalog entries from the database.
    /// The original photo files on disk are never touched.
    /// </summary>
    Task DeleteAsync(long libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the root path of an existing library.
    /// </summary>
    Task UpdateRootPathAsync(long libraryId, string newRootPath, CancellationToken cancellationToken = default);
}
