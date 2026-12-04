using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence contract for the scan audit trail.</summary>
public interface IScanGenerationRepository
{
    Task<ScanGeneration> AddAsync(ScanGeneration generation, CancellationToken cancellationToken = default);

    /// <summary>Returns the most recent generation for the library, or null if it was never scanned.</summary>
    Task<ScanGeneration?> GetLatestForLibraryAsync(long libraryId, CancellationToken cancellationToken = default);
}
