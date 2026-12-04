# ADR 0034 — Google Photos Takeout Ingestion & Sidecar Restoration

- **Status:** Accepted
- **Date:** 2026-09-14
- **Deciders:** Core Team

## Context

Users migrating from Google Photos export their entire library via Google Takeout.
A real-world inspection of a 50 GB Google Photos Takeout archive revealed:
1. Over 20,500 media files (.jpg, .png, .mp4, .mov, .avi) accompanied by over 35,500 JSON sidecar files (`.supplemental-metadata.json` and `metadata.json`).
2. Google Photos strips or fails to embed original EXIF timestamps and GPS into many exported files (especially downloaded, edited, or scanned photos), preserving the true capture timestamp and coordinates only inside companion JSON sidecars (`photoTakenTime.timestamp` and `geoData`).
3. Google Takeout exports user albums as individual directory folders containing a `metadata.json` file with album title, description, and date, but also duplicates photos across both album folders and chronological year folders (`Photos from YYYY`).
4. Companion JSON files record tagged people recognized by Google Photos (`people: [{ "name": "..." }]`) and favorite flags (`favorited: true`).
5. Filename variations exist across Takeout exports:
   - Primary: `<filename>.supplemental-metadata.json` (e.g. `DSC03024.JPG.supplemental-metadata.json`).
   - Secondary: `<filename>.json` or `<nameWithoutExt>.json`.
   - Numbered duplicates: `photo(1).jpg` paired with `photo.jpg(1).json` or `photo(1).jpg.supplemental-metadata.json`.
   - Truncated names: Google Takeout truncates filenames longer than ~47 characters.
   - Non-album folders: `Photos from YYYY`, `Trash`, and `Archive` contain media but are not user albums.

Without native Takeout support, a generic scanner catalogs 35,500 `.json` files as fake media items, displays incorrect download/modification dates instead of capture dates, loses GPS locations, discards tagged people, and misses the user's curated albums.

All operations must strictly honor durable rules:
- **Rule 2 (Sacred Originals):** The Takeout folder must be treated as strictly read-only. Never rename, move, write to, or delete any file in the source archive.
- **Rule 3 (Offline / Privacy):** 100% offline, zero network requests, zero telemetry.
- **Rule 4 (Zero Dependency Gate):** Pure .NET 10 System.Text.Json parsing with zero third-party dependencies.

## Decision

We introduced native, read-only Google Photos Takeout ingestion and sidecar metadata parsing across Core, Infrastructure, and App layers:

1. **Domain Abstractions (`PictureOrganizer.Core`):**
   - `GooglePhotosMediaMetadata`: Captures `Title`, `Description`, `PhotoTakenTimeUtc`, `GpsLatitude`, `GpsLongitude`, `GpsAltitude`, `IsFavorite`, and `People` names.
   - `GooglePhotosAlbumMetadata`: Captures `Title`, `Description`, and `DateUtc` from folder `metadata.json`.
   - `IGooglePhotosSidecarReader`: Contract for sidecar file resolution and JSON parsing.
   - `ImageFormats.IgnoredSidecarExtensions`: Identifies `.json`, `.html`, `.htm`, `.info` to filter them out during file enumeration.

2. **Scanner & Sidecar Resolver (`PictureOrganizer.Infrastructure`):**
   - `FileSystemLibraryScanner`: Automatically skips ignored sidecar files so JSON files do not populate the media catalog as media rows.
   - `GooglePhotosSidecarReader`: Multi-tier sidecar locator supporting `.supplemental-metadata.json`, `.json`, numbered duplicates (`name.jpg(1).json`), and truncated prefixes.
   - `ReadAlbumMetadata`: Detects Google Photos album directories via `metadata.json`, extracting album title while explicitly filtering out chronological year folders (`Photos from *`), `Trash`, and `Archive`.
   - `IsTakeoutDirectory`: High-performance detection of Takeout archive structures to guide user notifications.

3. **Pipeline Enrichment (`MediaProcessingService`):**
   - Fallback `DateTakenUtc`: When EXIF capture date is missing, populates the catalog with `photoTakenTime` from the companion sidecar.
   - Fallback GPS: When EXIF GPS is missing, populates `GpsLatitude` and `GpsLongitude` from `geoData`.
   - Favorites: If `favorited: true` in sidecar, automatically marks `is_favorite = 1` on the media item.
   - People & Tags: Automatically registers recognized people into `person` table and assigns them as searchable tags on the media item.
   - Album Reconstitution: When photos reside within an album folder with `metadata.json`, automatically creates the album in the `album` table and associates the photo in `album_item`.

4. **UI Integration (`PictureOrganizer.App`):**
   - `LibraryViewModel`: Automatically detects when a newly added folder is a Google Photos Takeout archive and informs the user that albums, capture dates, GPS, and people tags will be imported automatically.
   - `LibraryEntryViewModel`: Exposes `IsTakeout` property for library badges.

## Consequences

- **Positive:** Seamless migration experience for Google Photos users without requiring third-party Python scripts or exiftool.
- **Positive:** Complete restoration of capture timestamps, GPS locations, favorites, albums, and people tags for tens of thousands of photos.
- **Positive:** 100% read-only adherence to Rule 2; original files are untouched.
- **Positive:** Zero third-party dependencies added (Rule 4).
- **Positive:** 100% offline, private execution (Rule 3).
- **Positive:** Fully covered by automated unit and integration tests.
