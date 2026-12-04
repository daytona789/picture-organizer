using System.Text;

namespace PictureOrganizer.Core.Catalog;

/// <summary>
/// Canonical form of Windows paths stored in the catalog.
/// Deliberately pure string logic (no filesystem access) so rules are testable and stable.
/// Comparisons are case-insensitive (NTFS default); the NOCASE collation in SQLite mirrors this.
/// Known limitation: Unicode case folding beyond ASCII is delegated to the database's NOCASE
/// collation, matching ASCII-only folding. Revisit if real libraries show conflicts.
/// </summary>
public static class CatalogPaths
{
    /// <summary>Returns the canonical path used for identity comparisons.</summary>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var trimmed = path.Trim();
        var builder = new StringBuilder(trimmed.Length);

        foreach (var current in trimmed)
        {
            var next = current switch
            {
                '/' => '\\',
                _ => current,
            };

            // Collapse repeated separators (except the leading \\ of UNC paths).
            var isRepeatSeparator =
                next == '\\'
                && builder.Length > 0
                && builder[^1] == '\\'
                && !(builder.Length == 1 && IsUncPrefix(trimmed));

            if (!isRepeatSeparator)
            {
                builder.Append(next);
            }
        }

        // Drop one trailing separator unless the result is a drive/UNC root like "C:\" or "\\server\share".
        if (builder.Length > 3 && builder[^1] == '\\')
        {
            builder.Length -= 1;
        }

        return builder.ToString();
    }

    private static bool IsUncPrefix(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
        || path.StartsWith("//", StringComparison.Ordinal);
}
