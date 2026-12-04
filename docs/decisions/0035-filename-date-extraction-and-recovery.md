# ADR 0035 — Filename Date Extraction & Fallback Recovery

- **Status:** Accepted
- **Date:** 2026-10-09
- **Deciders:** Core Team

## Context

When users import photo libraries, camera rolls, or archives (such as Google Photos Takeout, WhatsApp exports, and manual file copies), many images lack EXIF capture timestamps (`DateTimeOriginal` / `DateTime`). In addition, companion JSON sidecars are not always available for every file (e.g. screenshots, videos, or downloaded pictures).

Prior to this milestone, when both EXIF and sidecar metadata were absent, `MediaProcessingService` defaulted `dateTaken` to `item.LastWriteTimeUtc`. Because downloading an archive or moving files across filesystems updates the NTFS last-write timestamp to the download or extraction moment (e.g., October 2026), these files were assigned a 2026 capture timestamp in the catalog.

As a result, browsing the chronological Timeline displayed an anomaly: hundreds of photos appeared in "October 2026", and then immediately jumped backwards to "August 2022" (when genuine EXIF items began).

However, modern smartphones and cameras encode the exact capture timestamp in their standardized filenames:
- Android / Camera roll: `IMG_20220815_143022.jpg`, `VID_20210520_091530.mp4`, `20220815_143022.jpg`
- Google Pixel: `PXL_20220815_143022123.jpg`, `PXL_20220815_143022123.PORTRAIT.jpg`
- Screenshots: `Screenshot_2022-08-15-14-30-22.png`, `Screenshot_20220815-143022.png`, `Screen Shot 2022-08-15 at 14.30.22.png`
- WhatsApp / Signal: `IMG-20220815-WA0001.jpg`, `VID-20220815-WA0002.mp4`
- Nokia / Windows Phone: `WP_20220815_14_30_22_Pro.jpg`

Users also need a way to repair already-scanned catalog databases without having to delete and re-scan the entire library from scratch.

## Decision

1. **Pure Domain Parser (`PictureOrganizer.Core`):**
   - Created `FilenameDateParser` in `src/PictureOrganizer.Core/Media/FilenameDateParser.cs`.
   - Uses compiled `[GeneratedRegex]` patterns for compact camera dates, delimited screenshot dates, macOS screenshot formats, WhatsApp tags, and date-only fallbacks.
   - Enforces strict validation: $1970 \le \text{year} \le \text{Now} + 1$, valid months and days according to `DateTime.DaysInMonth`, and valid 24h/12h times.
   - Zero external dependencies (pure .NET 10).

2. **Precedence Hierarchy in `MediaProcessingService` (`PictureOrganizer.Infrastructure`):**
   1. EXIF metadata `DateTimeOriginal` / `DateTime`
   2. Google Photos Takeout sidecar `photoTakenTime`
   3. Filename Date Parser `FilenameDateParser.TryParse(fileName)`
   4. Filesystem `LastWriteTimeUtc` fallback

3. **Catalog Recovery Engine (`IMediaMetadataRepository` & `SqliteMediaMetadataRepository`):**
   - Implemented `RecoverDatesFromFilenamesAsync(long? libraryId = null, CancellationToken cancellationToken = default)`.
   - Identifies catalog items where `date_taken_utc` matched filesystem mtime (fallback) or was suspiciously newer than the filename timestamp (e.g. 2026 download date vs 2022 filename).
   - Preserves genuine EXIF dates (never overwrites a true camera EXIF timestamp).
   - Executes batch updates within a single SQLite transaction.

4. **UI Recovery Action (`TimelineViewModel` & `TimelinePage.xaml`):**
   - Added `FixDatesFromFilenamesCommand` and "📅 Fix Dates from Filenames" button on the Timeline toolbar.
   - Shows live recovery feedback in the status bar (e.g., "Successfully recovered 142 photo dates from filenames!").
   - Automatically reloads the timeline at offset 0 upon completion so the pictures immediately fall into their proper chronological months and years.

5. **Rule 2 Adherence (Sacred Originals):**
   - Original photographs on disk are completely untouched. Files are never renamed, rewritten, moved, or modified. Only the catalog database `media_metadata` table is updated.

## Consequences

- **Positive:** Resolves the 2026 $\to$ 2022 timeline jump for both new scans and existing catalogs.
- **Positive:** Photos from phones, cameras, WhatsApp, and screenshots without EXIF are accurately grouped into their real capture months.
- **Positive:** 100% offline, zero dependencies, zero performance penalty during scanning.
