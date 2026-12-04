using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Retention controls for the organizer operation journal (ADR 0052). The journal itself stays
/// append-only (ADR 0049): this service is the only place that copies it out or clears it, and
/// both actions run only because the user asked for them. Nothing prunes the journal on its own.
/// </summary>
public interface IFileOperationJournalService
{
    /// <summary>Number of recorded operations, so growth is visible before any retention action.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes every recorded operation to a new UTF-8 CSV file in the exports directory, oldest
    /// first. A destination that already exists is reported as a conflict and never overwritten.
    /// </summary>
    Task<ExportResult> ExportCsvAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes every journal row and returns how many were removed. Only ever called from an
    /// explicit, confirmed user action; files on disk and the photo catalog are untouched.
    /// </summary>
    Task<int> ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-checks the given journal rows against the file system and reports whether each recorded
    /// destination still exists at the recorded size. The Organize page passes the rows it is
    /// currently showing, so verification honours the active filter and page (ADR 0056). Strictly
    /// read-only, and a size match is not a claim of byte-for-byte identity.
    /// </summary>
    Task<JournalVerificationResult> VerifyAsync(
        IReadOnlyList<long> operationIds,
        CancellationToken cancellationToken = default);
}
