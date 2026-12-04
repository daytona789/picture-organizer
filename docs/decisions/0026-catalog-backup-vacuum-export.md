# ADR 0026: Catalog Database Maintenance, Online Backups, and Metadata Export

Date: 2026-09-11
Status: Accepted
Milestone: 20

## Context

Over time and across large collections (tens of thousands of photos, OCR text extractions, face embeddings, and tag associations), the SQLite catalog database file (`catalog.db`) accumulates deleted pages and fragmented B-trees. Users also need straightforward offline disaster recovery (corrupted drives, accidental folder moves) and catalog portability (exporting library metadata, user tags, albums, and OCR transcriptions without vendor lock-in).

Original photographs must remain strictly read-only and untouched under all circumstances.

## Decisions

### 1. Catalog Maintenance Abstractions & Entities (`PictureOrganizer.Core`)

Added `ICatalogMaintenanceService` and associated result entities in `PictureOrganizer.Core.Entities`:
- `IntegrityCheckResult`: Indicates database consistency (`isHealthy`) and captures PRAGMA diagnostic messages.
- `VacuumResult`: Reports database size before/after defragmentation, bytes reclaimed, and execution duration.
- `BackupInfo` / `BackupResult`: Encapsulates backup path, file name, byte size, creation timestamp, and success/failure status.
- `CatalogExportData` / `ExportResult`: Strongly-typed schema for portable JSON metadata exports containing libraries, media items, tags, album memberships, and OCR extracted texts.

### 2. SQLite Online Maintenance Implementation (`SqliteCatalogMaintenanceService`)

- **Integrity Verification:** Executes `PRAGMA integrity_check;`. A clean database yields `["ok"]`.
- **Vacuum & Optimization:** Runs `VACUUM;` to rebuild the database file and reclaim unused space, followed by `PRAGMA optimize;` to update SQLite query planner statistics and analyzer tables.
- **Online Backups:** Employs SQLite's native `VACUUM INTO $destination;`. This allows safe, atomic, point-in-time database snapshots while connections remain open. Backup filenames use timestamped nomenclature `catalog-backup-yyyyMMdd-HHmmss-fff.db` in `%LOCALAPPDATA%\PictureOrganizer\backups\`, with optional user-selected custom destinations.
- **Metadata Export:** Exports an open, human-readable JSON catalog structure with millisecond timestamped file names to `%LOCALAPPDATA%\PictureOrganizer\exports\` (or custom paths), linking library paths, file sizes, user-created tags, album memberships, and OCR transcriptions.
- **Amended by ADR 0047 (milestone 39):** custom destinations are still supported, but only as *new* files. Both operations now prefer a suffixed unique default name; a custom path that already exists is rejected with an "already exists" error and left untouched (`VACUUM INTO` never overwrites; exports use `FileMode.CreateNew`).

### 3. Settings & Maintenance WPF UI (`SettingsViewModel` & `SettingsPage.xaml`)

Created a dedicated Settings & Maintenance hub in the application:
- **Storage Locations:** Displays catalog database path, backups directory, and exports directory with one-click "Open Folder" action via `Process.Start`.
- **Database Health & Maintenance:** Provides "Run Integrity Check" and "Vacuum & Optimize Database" actions with progress indicators, status summaries, and reclaimed byte counters.
- **Catalog Backups:** "Create Backup Now" button with immediate refresh of the backup list, showing file names, creation dates, and human-formatted sizes.
- **Metadata Export:** "Export Metadata (JSON)" action generating full JSON archives and reporting item counts and target file paths.

## Consequences

- Users have full self-service maintenance and disaster recovery tools built directly into the app.
- Database backups and exports run 100% offline, with zero external network access and zero telemetry.
- Original photographs remain completely untouched and read-only.
