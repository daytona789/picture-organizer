namespace PictureOrganizer.Core.Media;

/// <summary>
/// Service abstraction for opening and managing in-app video playback.
/// </summary>
public interface IVideoPlayerService
{
    /// <summary>True if a video is currently loaded in the in-app player.</summary>
    bool IsOpen { get; }

    /// <summary>Opens the specified video file in the in-app player.</summary>
    void OpenVideo(string filePath, string title, double? durationSeconds = null);

    /// <summary>Stops playback and closes the in-app player.</summary>
    void CloseVideo();
}
