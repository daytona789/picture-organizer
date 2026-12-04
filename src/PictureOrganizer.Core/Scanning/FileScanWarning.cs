namespace PictureOrganizer.Core.Scanning;

/// <summary>Why a single path produced a warning during a scan.</summary>
public enum FileScanWarningKind
{
    /// <summary>A directory could not be enumerated. Its contents are unproven.</summary>
    DirectoryAccess,

    /// <summary>The file was seen but its metadata (size/mtime) could not be read.</summary>
    FileMetadata,
}

/// <summary>A non-fatal problem recorded for one path during a scan. Scans never stop for these.</summary>
public sealed record FileScanWarning(string NormalizedPath, FileScanWarningKind Kind, string Message);
