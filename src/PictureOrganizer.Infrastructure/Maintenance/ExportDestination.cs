using System.IO;

namespace PictureOrganizer.Infrastructure.Maintenance;

/// <summary>
/// Chooses a destination that does not exist yet (ADR 0047). Shared by every maintenance export
/// so the overwrite guard behaves identically: without an explicit request a timestamped name is
/// generated and suffixed until free; an explicit path is honoured, but an existing file is a
/// conflict rather than a replacement.
/// </summary>
internal static class ExportDestination
{
    public static (string Path, string? Error) Resolve(
        string? customDestinationPath,
        string defaultDirectory,
        string filePrefix,
        string extension)
    {
        if (!string.IsNullOrWhiteSpace(customDestinationPath))
        {
            var fullPath = Path.GetFullPath(customDestinationPath);
            if (File.Exists(fullPath))
            {
                return (fullPath, $"'{Path.GetFileName(fullPath)}' already exists. Existing files are never overwritten; choose another name.");
            }

            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            return (fullPath, null);
        }

        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var candidate = Path.Combine(defaultDirectory, $"{filePrefix}-{timestamp}{extension}");
        var suffix = 1;

        while (File.Exists(candidate))
        {
            candidate = Path.Combine(defaultDirectory, $"{filePrefix}-{timestamp}-{suffix}{extension}");
            suffix++;
        }

        return (candidate, null);
    }
}
