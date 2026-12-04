using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace PictureOrganizer.App.Services;

/// <summary>
/// Explorer integration for journal row actions (ADR 0054). Only ever shows existing paths; it
/// never creates, repairs, or deletes a folder to make a reveal succeed.
/// </summary>
public sealed class WpfShellService : IShellService
{
    public RevealOutcome RevealFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return RevealOutcome.NotPossible;
        }

        try
        {
            if (File.Exists(filePath))
            {
                Start("explorer.exe", $"/select,\"{filePath}\"");
                return RevealOutcome.FileSelected;
            }

            // The journal records what was written, not what still exists, so a missing file is
            // an expected outcome rather than an error.
            var folder = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                Start("explorer.exe", folder);
                return RevealOutcome.FolderOpened;
            }

            return RevealOutcome.NotPossible;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException
                or Win32Exception)
        {
            return RevealOutcome.NotPossible;
        }
    }

    private static void Start(string fileName, string arguments) =>
        Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = true });
}
