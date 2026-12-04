namespace PictureOrganizer.App.Services;

/// <summary>Abstraction over the native folder picker so ViewModels stay testable.</summary>
public interface IFolderPickerService
{
    /// <summary>
    /// Shows a folder picker. Returns the selected folder path, or null when cancelled.
    /// The returned path has not yet been validated by the application.
    /// </summary>
    string? PickFolder(string title);
}
