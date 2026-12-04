# ADR 0042: Video Thumbnailing and Duration Indexing

## Context
Personal photo collections frequently intermingle photos with video recordings (smartphone video clips, action camera videos, drone footage, etc.).
Common video formats include `.mp4`, `.mov`, `.m4v`, `.avi`, `.mkv`, and `.wmv`.
Without native video support:
1. Video files in scanned folders were previously unprocessable or rendered as missing/broken thumbnails in the gallery.
2. Users could not distinguish photos from video clips, nor see clip lengths at a glance.
3. Adding heavy external dependencies such as FFmpeg binaries or third-party codecs violates project principles: "No paid services, zero installer bloat, Windows-only, offline, and lightweight."

## Decisions

### 1. Extended Format Classification (`MediaFormats` / `ImageFormats`)
- Added `VideoExtensions` (`.mp4`, `.mov`, `.m4v`, `.avi`, `.mkv`, `.wmv`, `.webm`, `.3gp`) to `ImageFormats.cs`.
- Unified into `ProcessableExtensions` and introduced convenience aliases via `MediaFormats` (`IsVideo`, `IsImage`, `IsProcessable`).
- Video files are automatically scanned and cataloged alongside photos without modifying any originals.

### 2. Native Windows Shell Video Thumbnailing (`ShellVideoThumbnailGenerator`)
- Implemented `ShellVideoThumbnailGenerator` utilizing Windows Shell `IShellItemImageFactory` via COM P/Invoke (`SHCreateItemFromParsingName` and `GetImage`).
- Uses Windows Media Foundation hardware-accelerated decoders native to Windows 10/11.
- Converts the resulting `HBITMAP` into a 32-bit top-down DIB buffer via Win32 `GetDIBits` and writes standard high-quality JPEG thumbnails using `MagickImage`.
- Cleans up all GDI device contexts, bitmaps, and COM interfaces in `finally` blocks, preventing resource and handle leaks.
- Integrated transparently into `MagickThumbnailGenerator`, automatically delegating video extensions to `ShellVideoThumbnailGenerator`.

### 3. Duration & Creation Date Indexing
- Added database migration `0018_video_duration.sql` adding column `duration_seconds REAL` to table `media_metadata`.
- Updated `SqliteMediaMetadataRepository` to persist and retrieve `duration_seconds`.
- Enhanced `ExifMetadataReader` to extract duration and creation timestamps from QuickTime/MP4 headers (`QuickTimeMovieHeaderDirectory`, `AviDirectory`) with native Windows Shell Property System fallback (`IShellItem2`, `PKEY_Media_Duration`, `PKEY_Media_DateEncoded`).
- Updated `SqliteGalleryQuery` and `SqliteSearchQuery` projections to populate `DurationSeconds` on `GalleryEntry`.

### 4. UI Video Badging and Details Inspection
- Exposed `IsVideo` and `DurationText` on `GalleryTileViewModel`.
- Added high-contrast overlay duration badges (`▶ mm:ss` or `▶ h:mm:ss`) on video thumbnails in `GalleryPage`, `SearchPage`, `AlbumsPage`, `TimelinePage`, and `PeoplePage`.
- Added a dedicated "Duration" line in the details panel for video items.

## Consequences
- Videos are smoothly cataloged and thumbnailed using native Windows codecs.
- Users can immediately distinguish photos from videos and see duration.
- Zero external executable or bulky NuGet packages added (FFmpeg not required).
- Original media files remain 100% read-only and sacred.
