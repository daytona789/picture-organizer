using System.Runtime.InteropServices;
using System.Windows;

namespace PictureOrganizer.App.Services;

/// <summary>WPF clipboard implementation. Must run on the UI (STA) thread, which commands do.</summary>
public sealed class ClipboardService : IClipboardService
{
    public bool TryCopy(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        try
        {
            // Another process can hold the clipboard open (COMException), and a non-STA caller
            // would fail too. Neither is worth crashing the page over.
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or ThreadStateException)
        {
            return false;
        }
    }
}
