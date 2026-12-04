# ADR 0031: Non-Destructive File Organizer & Exporter

Date: 2026-09-14
Status: Accepted
Milestone: 25

## Context

Users accumulate unstructured photo folders (e.g. camera dumps, messaging downloads, multi-folder chaos) and need to export or structure them cleanly into chronological hierarchies (e.g. `YYYY/YYYY-MM` or `YYYY/MM`) with standardized file naming.

Per Rule 2 of `AGENTS.md`:
> Original photographs are sacred. Scanning is read-only. Never rename, move, rotate, rewrite metadata, or delete an original file. "Missing" is not "deleted". No feature ever deletes automatically.

Therefore, any file organization capability in Picture Organizer must be **non-destructive**, operating strictly via safe copying to a user-selected target destination without altering the originals.

## Decisions

### 1. Non-Destructive Copy Semantics

- **Copy Only, Never Move or In-Place Rename:** The source files are strictly read-only. Files are copied to a designated target root using `File.Copy(overwrite: false)`.
- **Duplicate & Conflict Resolution:**
  - ~~If a file already exists at the target path with identical byte size, it is flagged as `IsIdentical` and skipped (avoiding redundant disk I/O).~~ **Amended by ADR 0047 (milestone 39):** equal byte size is only a pre-check; a destination is `IsIdentical` only after a byte-for-byte content comparison. Same-size/different-content files become conflicts and are copied under a numeric suffix.
  - If a file already exists at the target path with different byte size or if multiple distinct source photos map to the exact same destination filename in the same session, a unique numeric suffix is generated (e.g., `photo_1.jpg`, `photo_2.jpg`). Overwriting existing files is strictly prevented.
- **Timestamp Preservation:** When a file is copied, its original filesystem timestamps (`CreationTimeUtc` and `LastWriteTimeUtc`) are preserved on the destination copy.

### 2. Core Abstractions & Layout Options (`PictureOrganizer.Core`)

In `IFileOrganizerService.cs`:
- `OrganizeFolderStructure` enum:
  - `YearSlashYearMonth` (`YYYY/YYYY-MM`)
  - `YearSlashMonth` (`YYYY/MM`)
  - `YearMonthDay` (`YYYY/YYYY-MM-DD`)
  - `YearOnly` (`YYYY`)
  - `Flat` (all in target directory root)
- `OrganizeFileNameFormat` enum:
  - `Original` (preserves existing filename)
  - `DatePrefixed` (`YYYY-MM-DD_filename.ext`)
  - `DateTimePrefixed` (`YYYYMMDD_HHmmss_filename.ext`)
- `OrganizeRequest`: Defines target directory, folder structure, naming convention, and optional source filter (`LibraryId`, `AlbumId`, or entire catalog).
- `OrganizePlanItem` & `OrganizePlan`: Provides detailed dry-run projections prior to copying.
- `OrganizeProgress` & `OrganizeResult`: Real-time progress and summary metrics.

### 3. Infrastructure Implementation (`SqliteFileOrganizerService`)

- Queries catalog photos with `date_taken_utc` from `media_metadata`, falling back to `last_write_time_utc` when EXIF capture date is unavailable.
- Supports filtering across:
  - An entire library (`library_id = $libId`)
  - A standard album (`album_item` join)
  - A dynamic smart album (`SmartAlbumCriteria` query matching ratings, favorites, tags, people, and FTS keywords)
  - The entire catalog (all libraries)
- Implements `CreatePlanAsync` for dry-run simulation and conflict detection.
- Implements `ExecuteAsync` with throttled progress reporting and cooperative cancellation via `CancellationToken`.

### 4. Application UI & Workflow (`OrganizeViewModel` & `OrganizePage`)

- First-class top-level page accessible from the sidebar navigation (`NavigationKeys.Organize`).
- Intuitive card layout:
  1. Source selection: Library, Album (standard and smart), or Entire Catalog.
  2. Destination directory picker via `IFolderPickerService`.
  3. Folder structure and naming pattern dropdowns.
  4. Optional checkbox: "Add destination folder as a new library in Picture Organizer upon completion".
  5. Dry-run Preview button generating a live projection card and sample mapping table showing source and destination paths, conflict status, and identical skips.
  6. "Start Organizing (Safe Copy)" button with live progress bar, file count, and cancel button.
  7. Success banner with "Open Destination Folder" shortcut opening Windows Explorer.

## Consequences

- Users can safely organize, deduplicate, and export thousands of photos into structured directory trees.
- Absolute compliance with Rule 2 is maintained: original photographs remain untouched and immutable.
- The destination folder can optionally be registered immediately as a new managed library.
- Zero new third-party NuGet packages introduced (pure BCL `System.IO` and WPF).

## Amendments

- **Amended by ADR 0049 (milestone 41):** every actual copy attempt (`Copied`,
  `ConflictCopied`, `Failed`) is appended to the `file_operation` journal and shown in a
  "Recent File Operations" card on the Organize page. Byte-identical skips and sources that
  vanished before the copy are deliberately not journaled, so re-running an export does not
  grow the table. The journal is append-only and its failure never fails a copy.
