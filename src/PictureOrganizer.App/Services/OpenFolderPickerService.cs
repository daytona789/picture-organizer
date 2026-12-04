using Microsoft.Win32;

namespace PictureOrganizer.App.Services;

/// <summary>WPF OpenFolderDialog implementation (.NET 8+ inbox, no extra dependency).</summary>
public sealed class OpenFolderPickerService : IFolderPickerService
{
    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
