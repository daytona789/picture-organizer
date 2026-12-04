using System.IO;
using System.Text.RegularExpressions;

namespace PictureOrganizer.Core.Media;

/// <summary>
/// Resolves user-meaningful album names from media directory paths (such as Google Photos Takeout
/// album folders where <c>metadata.json</c> was split into another archive, or user-organized
/// subfolder hierarchies) while filtering out chronological, system, and library-root directories.
/// </summary>
public static partial class FolderAlbumResolver
{
    private static readonly HashSet<string> ExcludedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Trash",
        "Bin",
        "Archive",
        "Google Photos",
        "Google Foto's",
        "Takeout",
        "DCIM",
        "Camera",
        "Camera Roll",
        "Screenshots",
        "Pictures",
        "Photos",
        "Downloads",
        "Download",
        "Saved Pictures",
        "WhatsApp Images",
        "WhatsApp Video"
    };

    // Matches Google Photos Takeout chronological year folders across common languages:
    // "Photos from 2022", "Photos de 2022", "Fotos von 2022", "Fotos de 2022", "Foto dal 2022", "Foto's uit 2022"
    [GeneratedRegex(@"^(?:Photos\s+from|Photos\s+de|Fotos\s+von|Fotos\s+de|Foto\s+dal|Foto's\s+uit)\s+\d{4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TakeoutChronologicalFolderRegex();

    // Matches pure year (YYYY), year-month (YYYY-MM / YYYY_MM), or date (YYYY-MM-DD / YYYY_MM_DD) folders
    [GeneratedRegex(@"^(?:19\d{2}|20\d{2})(?:[-_](?:0[1-9]|1[0-2])(?:[-_](?:0[1-9]|[12]\d|3[01]))?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex DateOnlyFolderRegex();

    // Matches standard DCIM camera subfolders like "100APPLE", "101CANON", "100ANDRO", "100MEDIA"
    [GeneratedRegex(@"^\d{3}[A-Z0-9_]{5}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DcimSubfolderRegex();

    /// <summary>
    /// Resolves a candidate album title from a media item's directory path, or returns <c>null</c>
    /// if the directory is the library root or a non-album chronological/system folder.
    /// </summary>
    public static string? ResolveAlbumTitle(string? directoryPath, string? libraryRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return null;
        }

        var normalizedDir = TrimTrailingSeparators(directoryPath.Trim());
        if (normalizedDir.Length == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(libraryRootPath))
        {
            var normalizedRoot = TrimTrailingSeparators(libraryRootPath.Trim());
            if (string.Equals(normalizedDir, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        var folderName = ExtractLeafFolderName(normalizedDir);
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return null;
        }

        if (IsExcludedFolderName(folderName))
        {
            return null;
        }

        return folderName;
    }

    /// <summary>
    /// Returns <c>true</c> if the folder name is a chronological bucket, system folder, or camera roll container
    /// that should never be imported as a named user album.
    /// </summary>
    public static bool IsExcludedFolderName(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return true;
        }

        var trimmed = folderName.Trim();
        if (ExcludedFolderNames.Contains(trimmed))
        {
            return true;
        }

        if (TakeoutChronologicalFolderRegex().IsMatch(trimmed))
        {
            return true;
        }

        if (DateOnlyFolderRegex().IsMatch(trimmed))
        {
            return true;
        }

        if (DcimSubfolderRegex().IsMatch(trimmed))
        {
            return true;
        }

        return false;
    }

    private static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '\\', '/');

    private static string ExtractLeafFolderName(string normalizedPath)
    {
        var lastBackslash = normalizedPath.LastIndexOf('\\');
        var lastSlash = normalizedPath.LastIndexOf('/');
        var lastSep = Math.Max(lastBackslash, lastSlash);
        var leaf = lastSep >= 0 ? normalizedPath[(lastSep + 1)..] : normalizedPath;

        // Drive root like "C:" is not an album name
        if (leaf.EndsWith(':'))
        {
            return string.Empty;
        }

        return leaf.Trim();
    }
}
