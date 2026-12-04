# ADR 0037 — Google Photos Takeout Folder-to-Album Auto-Importer

## Status

Accepted — Milestone 30

## Context

In Milestone 27 (ADR 0034), `GooglePhotosSidecarReader` created albums when an album directory contained a `metadata.json` file. In practice:
1. **Multi-archive Google Photos Takeout splits**: When Google Takeout splits an export across multiple `.zip` archives (`takeout-001.zip`, `takeout-002.zip`, etc.), `metadata.json` is written to only one archive split. Album folders extracted from other splits lack `metadata.json` and were previously skipped.
2. **Already-scanned libraries & subfolder hierarchies**: Users who had already scanned their libraries or organized photos into named subfolders had no way to populate logical albums from existing `directory_path` entries without re-running full media processing from scratch.

## Decision

1. **Pure Folder Album Resolution (`FolderAlbumResolver`)**:
   - Introduced `PictureOrganizer.Core.Media.FolderAlbumResolver` using source-generated regexes (`[GeneratedRegex]`) to extract user-meaningful album names from `directory_path` while excluding:
     - The library root directory itself (case-insensitive comparison).
     - Multi-language Google Takeout chronological buckets (`Photos from YYYY`, `Photos de YYYY`, `Fotos von YYYY`, `Fotos de YYYY`, `Foto dal YYYY`, `Foto's uit YYYY`).
     - Pure date/year folders (`YYYY`, `YYYY-MM`, `YYYY_MM`, `YYYY-MM-DD`).
     - Standard camera and system containers (`DCIM`, `100APPLE`, `101CANON`, `Camera`, `Camera Roll`, `Screenshots`, `Trash`, `Bin`, `Archive`, `Takeout`, `Google Photos`, `Pictures`, `Photos`, `Downloads`).
2. **Retroactive Catalog Folder Album Import (`IAlbumRepository.ImportFolderAlbumsAsync`)**:
   - Added `ImportFolderAlbumsAsync` to `IAlbumRepository` and implemented it in `SqliteAlbumRepository`.
   - Scans all present cataloged `media_item` rows, resolves each directory via `metadata.json` `"title"` (when present on disk) or `FolderAlbumResolver.ResolveAlbumTitle`, and links items to new or existing static albums inside a single SQLite transaction using `INSERT OR IGNORE`.
   - Never modifies smart albums and never touches source files on disk.
3. **Automatic Scan-Time Fallback (`MediaProcessingService`)**:
   - Updated `MediaProcessingService` to load the library root path into `ProcessingContext` and fall back to `FolderAlbumResolver.ResolveAlbumTitle` whenever `sidecarReader.ReadAlbumMetadata` returns `null`.
4. **One-Click UI Action (`AlbumsViewModel` & `AlbumsPage.xaml`)**:
   - Added `ImportFolderAlbumsCommand` and the **📁 Import Folder Albums** button to the Albums page header toolbar.

## Consequences

- **Positive**: Multi-part Google Photos Takeout exports and existing folder hierarchies are imported into logical albums in a single click or automatically during media processing, without copying or modifying original files.
- **Negative / Trade-offs**: None; zero new NuGet dependencies.
