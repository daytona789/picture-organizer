namespace PictureOrganizer.App.Services;

/// <summary>
/// Abstraction over the Windows clipboard (ADR 0054). Copying journal paths is user-initiated,
/// stays on this machine, and is never logged.
/// </summary>
public interface IClipboardService
{
    /// <summary>
    /// Places <paramref name="text"/> on the clipboard. Returns false when the text is empty or
    /// another application is holding the clipboard; never throws.
    /// </summary>
    bool TryCopy(string text);
}
