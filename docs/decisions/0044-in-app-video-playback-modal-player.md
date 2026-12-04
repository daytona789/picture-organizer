# ADR 0044: In-App Video Playback Modal Player

## Context
With Milestone 34 (Takeout Ingestion), Milestone 40 (Scan Checkpointing), and Milestone 42 (Video Thumbnailing & Duration Indexing), personal photo and video collections are seamlessly ingested and cataloged. Videos display high-contrast duration badges and thumbnail previews.

However, viewing a video previously required either leaving Picture Organizer to open an external application (like Windows Media Player or VLC) or revealing the file in Windows File Explorer. Users expect a seamless, in-app playback experience where clicking or double-clicking a video clip plays it immediately within the dark Fluent canvas.

Key constraints:
1. **Original files are sacred and read-only:** Video files must never be altered, rewritten, or locked by playback engines.
2. **Privacy-first & offline:** Zero network requests, zero telemetry, zero cloud streaming.
3. **No heavy external binaries:** No bundling of external FFmpeg, libvlc, or bulky native wrappers.
4. **Clean MVVM and architectural layer boundaries:** Domain abstraction in Core (`IVideoPlayerService`), playback state in App ViewModel (`VideoPlayerViewModel`), hardware-accelerated presentation in WPF View (`VideoPlayerModal`).

## Decisions

### 1. Domain Service Abstraction (`IVideoPlayerService`)
- Added `IVideoPlayerService` to `PictureOrganizer.Core.Media`:
  - `bool IsOpen { get; }`
  - `void OpenVideo(string filePath, string title, double? durationSeconds = null)`
  - `void CloseVideo()`
- Allows page ViewModels across the application (`GalleryViewModel`, `TimelineViewModel`, `SearchViewModel`, `AlbumsViewModel`, `PlacesViewModel`, `GalleryDetailsViewModel`) to request video playback without taking direct dependencies on WPF UI controls or media elements.

### 2. State & Control ViewModel (`VideoPlayerViewModel`)
- Implemented `VideoPlayerViewModel` inheriting `ObservableObject` and implementing `IVideoPlayerService`.
- Manages complete player state:
  - Playback status: `IsOpen`, `IsPlaying`, `IsMuted`, `Volume` (with automatic un-mute on volume raise and clamping [0.0, 1.0]).
  - Position & Duration: `CurrentPosition`, `TotalDuration`, `PositionSeconds`, `TotalDurationSeconds`, `PositionFormatted` (`mm:ss` / `hh:mm:ss`), `DurationFormatted`.
  - Commands: `TogglePlayPauseCommand`, `ToggleMuteCommand`, `SeekRelativeCommand` (±5 seconds), `CloseCommand`, `OpenInExternalPlayerCommand` (launches system player via `ProcessStartInfo.UseShellExecute`), `RevealInExplorerCommand` (`explorer.exe /select,"path"`).
  - Decoupled Events: `PlayRequested`, `PauseRequested`, `SeekRequested`, `StopRequested` notifying the view layer without tight coupling.

### 3. Native WPF Hardware-Accelerated Modal View (`VideoPlayerModal`)
- Built `VideoPlayerModal.xaml` & `VideoPlayerModal.xaml.cs`:
  - Positioned as a window-level Fluent Dark modal overlay with `ZIndex="1000"` in `MainWindow.xaml`.
  - Backed by native WPF `MediaElement` utilizing Windows Media Foundation hardware-accelerated playback.
  - Configured with `LoadedBehavior="Manual"` and `UnloadedBehavior="Close"` to ensure zero background CPU usage and complete resource release on close.
  - Position tracking via `DispatcherTimer` running at 100ms intervals during active playback.
  - Interactive playback scrubber (`Slider`) with preview drag tracking (pausing timer during thumb drag and seeking on release).
  - Quick action controls: Play/Pause button, ±5s jump buttons, mute toggle, volume slider, external player button, and Explorer reveal.
  - Keyboard navigation: `Space` (Play/Pause), `Esc` (Close), `Left Arrow` (-5s), `Right Arrow` (+5s), `M` (Mute).

### 4. Tile & Inspector Integration
- In `GalleryPage`, `SearchPage`, `AlbumsPage`, `TimelinePage`, and `PlacesPage`:
  - Added double-click `MouseBinding` on video tiles to launch playback instantly.
  - Added a centered semi-transparent circular play icon overlay (`▶`) on video preview images in details panels.
  - Added a prominent `▶ Play Video` action button in the inspector sidebar when `Details.IsVideo` is true.

## Consequences
- Videos play instantly inside Picture Organizer with smooth 60fps hardware acceleration on Windows.
- No bulky third-party codec packages or FFmpeg binaries required.
- Keyboard shortcuts make video navigation effortless.
- Media handles and resources are reliably released when closing the modal player.
- Original files remain sacred and strictly read-only.
