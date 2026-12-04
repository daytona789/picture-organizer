using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Append-only audit trail of organizer file operations (ADR 0049).
/// There is deliberately no update or delete method: durable rule 8 requires an operation
/// journal, and a journal that can be rewritten is not a journal.
/// </summary>
public interface IFileOperationRepository
{
    Task<FileOperation> AddAsync(FileOperation operation, CancellationToken cancellationToken = default);

    /// <summary>Newest first, bounded by <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<FileOperation>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// One newest-first page for the Organize page (ADR 0055). <paramref name="outcome"/> narrows
    /// the rows; <see cref="FileOperationPage.TotalCount"/> counts every row for that same filter,
    /// not just the page. Read-only, like every other member here.
    /// </summary>
    Task<FileOperationPage> GetPageAsync(
        int offset,
        int limit,
        FileOperationOutcome? outcome = null,
        CancellationToken cancellationToken = default);
}
