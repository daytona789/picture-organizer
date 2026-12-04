namespace PictureOrganizer.Core.Scanning;

/// <summary>Coarse progress signal for UI display. Not raised per file.</summary>
public sealed record ScanProgress(int FilesProcessed, int FilesTotal, string CurrentPath);
