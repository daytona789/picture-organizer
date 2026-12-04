namespace PictureOrganizer.App.Services;

/// <summary>What happened when the app asked Windows to show a journal destination.</summary>
public enum RevealOutcome
{
    /// <summary>Explorer opened the destination folder with the copied file selected.</summary>
    FileSelected,

    /// <summary>The copied file is gone, so Explorer opened its containing folder instead.</summary>
    FolderOpened,

    /// <summary>Neither the file nor its folder exists any more, so nothing was opened.</summary>
    NotPossible,
}

/// <summary>
/// Abstraction over Windows Explorer so ViewModels never start processes or probe directories
/// (ADR 0054). Revealing is strictly read-only: it opens a window and changes nothing on disk.
/// </summary>
public interface IShellService
{
    /// <summary>
    /// Selects <paramref name="filePath"/> in Explorer, degrading to its folder when the file has
    /// since been removed. Never throws.
    /// </summary>
    RevealOutcome RevealFile(string? filePath);
}
