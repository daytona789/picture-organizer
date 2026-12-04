# Data model

Conventions first — every table follows them.

- **Timestamps:** UTC ISO-8601 round-trip strings (`DateTimeOffset.ToString("O")`), sortable
  as text. The application never stores local times.
- **Identity paths:** `COLLATE NOCASE` columns mirroring NTFS default case-insensitivity;
  canonical form produced by `CatalogPaths.Normalize` (backslashes, collapsed separators,
  no trailing separator, roots preserved). Display paths are stored separately, untouched.
- **Statuses:** TEXT CHECK-constrained enumerations (e.g., `'Present' | 'Missing'`).
  `Missing` is an observation after a successful full scan; it never means deleted.
- **Migrations:** ordered files `NNNN_name.sql` under `database/migrations/`, embedded into the
  Infrastructure assembly and applied transactionally; ledger in `schema_migration`.

## Current tables (migration 0001 + 0002)

### library
| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | |
| name | TEXT NOT NULL | user-chosen label |
| root_path | TEXT NOT NULL | display form of the folder root |
| normalized_root_path | TEXT NOT NULL UNIQUE COLLATE NOCASE | identity |
| created_at_utc | TEXT NOT NULL | |

### media_item
| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | stable media id used by future thumbnails/gallery |
| library_id | INTEGER FK → library | ON via PRAGMA foreign_keys |
| normalized_path | TEXT NOT NULL COLLATE NOCASE | unique per library |
| display_path | TEXT NOT NULL | original casing/format for UI |
| directory_path / file_name / extension | TEXT NOT NULL | query-friendly decomposition |
| file_size_bytes | INTEGER NOT NULL | change-detection hint (M2) |
| last_write_time_utc | TEXT NOT NULL | change-detection hint (M2) |
| date_added_utc | TEXT NOT NULL | catalog insertion time (scan start of adding scan) |
| status | TEXT NOT NULL DEFAULT 'Present' | Present / Missing |
| favorite | INTEGER NOT NULL DEFAULT 0 | user flag; survives rescans (ADR 0011) |
| rating | INTEGER NULL CHECK 1–5 or NULL | star rating; survives rescans (ADR 0011) |
| capture_date_utc | TEXT NULL | denormalized mirror of `media_metadata.date_taken_utc` (ADR 0046); kept in sync by migration-0020 triggers |

Indexes: composite `(library_id, status, capture_date_utc DESC, id DESC)` drives the
gallery/search/person/places pagers and every paged timeline query (ADR 0046), `(status)`,
`(file_name)`, `(file_size_bytes)` (0008). Migration 0020 also dropped `idx_media_item_library_id`
and the 0006 `idx_album_item_album` / 0012 `idx_person_face_person` indexes: each was a
prefix of a stronger UNIQUE/PK constraint and so only paid write cost.

### scan_generation
Audit trail of scanner runs (ADR 0007). Cancelled scans record nothing.

| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | |
| library_id | INTEGER FK → library | |
| started_at_utc / finished_at_utc | TEXT NOT NULL / TEXT | finished set for Completed and Failed |
| outcome | TEXT CHECK | `'Completed' \| 'Failed'` |
| files_seen / files_added / files_updated / files_unchanged / files_marked_missing / warning_count | INTEGER NOT NULL DEFAULT 0 | exact counts |

Index: `(library_id, started_at_utc DESC)`.

### background_job
Persistent work queue (ADR 0008). One row per unit of work; SQLite is authoritative.

| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | |
| library_id | INTEGER NULL FK → library | null for future whole-app jobs |
| kind | TEXT CHECK | `'Scan'` today |
| status | TEXT CHECK | Queued / Running / Completed / Failed / Cancelled |
| queued_at_utc | TEXT NOT NULL | order key for processing |
| started_at_utc / finished_at_utc | TEXT | |
| files_processed / files_total | INTEGER NOT NULL DEFAULT 0 | persisted live progress |
| scan_generation_id | INTEGER NULL FK → scan_generation | set for Completed/Failed scans |
| last_error | TEXT | failure reason, kept for diagnostics |
Index: `(status, queued_at_utc)`.
> Note: migration 0005 widened `kind` to include `'Thumbnails'`; migration 0014 rebuilt
> the table to widen `kind` to include `'Ocr'` (ADR 0025). Schema shown is post-0014.

### media_metadata
Extracted descriptive facts, 1:1 with media_item (ADR 0009). A row is **current** only
while `source_file_size_bytes` + `source_last_write_time_utc` match the media_item row.

`date_taken_utc` is mirrored onto `media_item.capture_date_utc` by migration-0020 triggers,
so paged queries sort a single-table column (index-ordered, no temp sort, no join) while
`media_metadata` remains the source of truth (ADR 0046).

| Column | Type | Notes |
|---|---|---|
| media_item_id | INTEGER PK FK → media_item | |
| source_file_size_bytes / source_last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps |
| camera_make / camera_model | TEXT NULL | EXIF Make/Model |
| date_taken_utc | TEXT NULL | DateTimeOriginal → IFD0 DateTime → XMP → file mtime fallback |
| width_px / height_px | INTEGER NULL | display-oriented source dimensions |
| orientation | INTEGER NOT NULL DEFAULT 1 CHECK 1..8 | raw EXIF orientation |
| gps_latitude / gps_longitude | REAL NULL | GPS IFD decimal degrees |

### thumbnail
One regenerable cache artifact per (media item, variant); variants are Grid (256 px) and
Preview (768 px), stored as stripped, auto-oriented JPEG q85 under the thumbnail cache
directory. Same staleness-stamp model as media_metadata plus `generated_at_utc`.

| Column | Type | Notes |
|---|---|---|
| media_item_id + variant | composite PK, FK → media_item | variant CHECK IN ('Grid','Preview') |
| relative_path | TEXT NOT NULL UNIQUE | cache-relative, forward slashes |
| format | TEXT NOT NULL CHECK = 'JPEG' | |
| width_px / height_px | INTEGER NOT NULL | derivative dimensions |
| source_file_size_bytes / source_last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps |
| generated_at_utc | TEXT NOT NULL |

### tag / media_tag (ADR 0011)
User labels, many-to-many with media items.

| Column | Type | Notes |
|---|---|---|
| tag: id | INTEGER PK | |
| tag: name | TEXT NOCASE UNIQUE | trimmed, unique case-insensitively |
| tag: created_at_utc | TEXT NOT NULL | |
| media_tag: media_item_id + tag_id | composite PK, FKs CASCADE | one row per assignment |
Index: `media_tag(tag_id)`.

### album / album_item (ADR 0011)
Logical collections referencing pictures in place — never copies. Deleting an album or
membership row cascades; media items are untouched.

| Column | Type | Notes |
|---|---|---|
| album: id | INTEGER PK | |
| album: name | TEXT NOCASE UNIQUE | |
| album: created_at_utc | TEXT NOT NULL | |
| album_item: id | INTEGER PK | insertion surrogate |
| album_item: album_id + media_item_id | UNIQUE pair, FKs CASCADE | |
| album_item: added_at_utc | TEXT NOT NULL | drives newest-first member browsing |
Index: `album_item(album_id, added_at_utc DESC, media_item_id DESC)` (ADR 0046; replaces the
plain prefix index from 0006).

### media_fts (ADR 0012)
External-content FTS5 index over file and folder names. Not a source of truth — always
rebuilt from `media_item` via `INSERT INTO media_fts(media_fts) VALUES('rebuild')`.

| Column | Type | Notes |
|---|---|---|
| file_name / directory_path | indexed TEXT | tokenized, prefix-matchable via quoted phrases |
| rowid | INTEGER | mirrors media_item.id; kept in sync by migration-0007 triggers |

### content_hash (ADR 0013)
SHA-256 cache powering exact-duplicate detection. Same staleness-stamp model as other
derivatives; freshness is judged against the live file at scan time.

| Column | Type | Notes |
|---|---|---|
| media_item_id | INTEGER PK, FK → media_item CASCADE | one hash per picture |
| file_size_bytes / last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps vs live file |
| sha256_hex | TEXT NOT NULL | 64 uppercase hex characters |
| hashed_at_utc | TEXT NOT NULL | last hashing time |
Index: `(sha256_hex)`; also `media_item(file_size_bytes)` for candidate grouping.

### perceptual_hash (ADR 0014)
Versioned dHash cache powering visual-similarity review. Same staleness-stamp model as
content_hash; freshness is judged against the live file at scan time, and a changed
`algo_version` invalidates rows at once.

| Column | Type | Notes |
|---|---|---|
| media_item_id | INTEGER PK, FK → media_item CASCADE | one hash per picture |
| algo_version | TEXT NOT NULL | e.g. "dhash-64-v1"; bump rehashes everything |
| hash_hex | TEXT NOT NULL | 16 uppercase hex characters (64-bit dHash) |
| file_size_bytes / last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps vs live file |
| hashed_at_utc | TEXT NOT NULL | last hashing time |
Index: `(algo_version)`.

### image_embedding (ADR 0017)
CLIP vectors powering meaning-based search. Same staleness model as content_hash /
perceptual_hash; freshness judged against the live file, version change reindexes all.

| Column | Type | Notes |
|---|---|---|
| media_item_id | INTEGER PK, FK → media_item CASCADE | one vector per picture |
| algo_version | TEXT NOT NULL | e.g. "clip-vit-b32-512-v1" |
| vector | BLOB NOT NULL | little-endian float32; 2048 bytes at 512 dims |
| source_file_size_bytes / source_last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps vs live file |
| indexed_at_utc | TEXT NOT NULL | last embedding time |
Index: `(algo_version)`.

### vision_suggestion (ADR 0019)
Advisory output of the optional local vision assistant. Never authoritative: tag
suggestions become real tags only via explicit human acceptance (which mirrors them
into tag / media_tag); captions are display-only facts. Pending rows are replaceable
scratch state — a new AI pass deletes this picture's pendings and inserts fresh ones.
Decisions (Accepted / Rejected / Edited) are the permanent human record.

| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | |
| media_item_id | INTEGER NOT NULL, FK → media_item CASCADE | suggestions die with the picture |
| kind | TEXT NOT NULL CHECK | 'Caption' or 'Tag' |
| content | TEXT NOT NULL | caption text or tag name |
| status | TEXT NOT NULL CHECK | 'Pending', 'Accepted', 'Rejected', 'Edited' (reserved) |
| model_id | TEXT NOT NULL | which local model produced it |
| created_at_utc / decided_at_utc | TEXT NOT NULL / TEXT NULL | decision timestamp set on decide |
Indexes: `(media_item_id)`; partial unique `(media_item_id)` WHERE pending Caption;
partial unique `(media_item_id, content COLLATE NOCASE)` WHERE pending Tag.

### detected_face (ADR 0021)
Bounding boxes and detection facts from YuNet (OpenCV Zoo). Cascades away on picture deletion.

| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | |
| media_item_id | INTEGER NOT NULL, FK → media_item CASCADE | |
| x / y / width / height | INTEGER NOT NULL | bounding box in image pixels |
| detection_score | REAL NOT NULL | YuNet confidence score |
| source_file_size_bytes / source_last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps vs live file |
| detected_at_utc | TEXT NOT NULL | |
Index: `(media_item_id)`.

### face_embedding (ADR 0021)
128-d unit-length feature vectors from SFace (OpenCV Zoo).

| Column | Type | Notes |
|---|---|---|
| face_id | INTEGER PK, FK → detected_face CASCADE | 1:1 with detected face |
| algo_version | TEXT NOT NULL | e.g. "sface-128-v1" |
| vector | BLOB NOT NULL | 512 bytes (128 float32 little-endian) |
| embedded_at_utc | TEXT NOT NULL | |
Index: `(algo_version)`.

### person / person_face (ADR 0021)
Recognized face clusters and user-named individuals.

| Column | Type | Notes |
|---|---|---|
| person: id | INTEGER PK | |
| person: name | TEXT NOT NULL COLLATE NOCASE | unique or generated name |
| person: created_at_utc | TEXT NOT NULL | |
| person_face: person_id + face_id | composite PK, FKs CASCADE | assigns face to person cluster |
| person_face: assigned_at_utc | TEXT NOT NULL | |
Indexes: `person(name COLLATE NOCASE)`, `person_face(person_id)`.

### media_face_scan (migration 0017)
Tracks face scanning status per media item so photos with zero faces are not re-analyzed repeatedly.

| Column | Type | Notes |
|---|---|---|
| media_item_id | INTEGER PK, FK → media_item CASCADE | 1:1 with media item |
| algo_version | TEXT NOT NULL | e.g. "yunet-sface-v1" |
| faces_detected_count | INTEGER NOT NULL DEFAULT 0 | number of faces found (0 if no faces) |
| source_file_size_bytes / source_last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps vs live file |
| scanned_at_utc | TEXT NOT NULL | UTC scan timestamp |
Index: `(algo_version)`.

### ocr_result / ocr_fts (ADR 0024, migration 0013)
Persisted optical character recognition text extracted offline via ONNX CPU, synchronized with FTS5.

| Column | Type | Notes |
|---|---|---|
| media_item_id | INTEGER PK, FK → media_item CASCADE | 1:1 with media item |
| full_text | TEXT NOT NULL | recognized text across all lines |
| line_count | INTEGER NOT NULL | number of recognized text lines |
| word_count | INTEGER NOT NULL | number of detected words |
| source_file_size_bytes / source_last_write_time_utc | INTEGER / TEXT NOT NULL | staleness stamps vs live file |
| extracted_at_utc | TEXT NOT NULL | UTC extraction timestamp |

FTS5 Virtual Table: `ocr_fts` indexing `full_text` with triggers `ocr_fts_ai`, `ocr_fts_ad`, `ocr_fts_au`.

### file_operation (migration 0021, ADR 0049)
Append-only journal of organizer copy attempts. The application has no update or delete path
for this table; a row describes destination work only, never an altered original.

| Column | Type | Notes |
|---|---|---|
| id | INTEGER PK | |
| occurred_at_utc | TEXT NOT NULL | when the copy attempt finished |
| outcome | TEXT NOT NULL | CHECK: `Copied`, `ConflictCopied`, `Failed` |
| source_path | TEXT NOT NULL | cataloged original that was read |
| destination_path | TEXT | file written, or attempted target on failure |
| file_size_bytes | INTEGER NOT NULL DEFAULT 0 | source size from the catalog |
| media_item_id | INTEGER | FK → `media_item(id)`, `ON DELETE SET NULL` |
| error | TEXT | exception message for `Failed` |

Index: `idx_file_operation_occurred (occurred_at_utc DESC, id DESC)`.
Only actual copy attempts are journaled: byte-identical skips and missing sources are not.
The table is included in database backups and deliberately excluded from JSON metadata
exports, which describe catalog content rather than filesystem actions.

## Connections, PRAGMA profile, and batching (ADR 0006, ADR 0046)

- **PRAGMA profile (every open):** `foreign_keys = ON`, `journal_mode = WAL`,
  `synchronous = NORMAL`, `busy_timeout = 5000`. Deliberate; verified by
  `MigrationRunnerTests.Database_uses_the_documented_pragma_profile`.
- **Pooling:** on (Microsoft.Data.Sqlite default). The pool keeps the native handle warm so
  repository calls pay a few microsecond state checks instead of a fresh open + PRAGMA
  roundtrips, and Microsoft.Data.Sqlite's internal per-connection statement cache stays
  effective across calls. Tests clear pools (`SqliteConnection.ClearAllPools()`) before
  deleting fixture files.
- **Write batching:** file scans insert/observe/reconcile in chunks of 256 (`AddRangeAsync`,
  `RecordObservationsAsync`, `SetStatusesAsync`), and single-row id fetches use
  `INSERT … RETURNING id` (no `last_insert_rowid()` roundtrips).

## Catalog Maintenance & Backups (ADR 0026, hardened by ADR 0047)

- **Database File:** `%LOCALAPPDATA%\PictureOrganizer\data\catalog.db`.
- **Integrity Verification:** Executed online via `PRAGMA integrity_check;`.
- **Optimization:** Periodic `VACUUM;` and `PRAGMA optimize;` reclaims freed storage and tunes query planner statistics.
- **Online Backups:** Atomic snapshots created via SQLite `VACUUM INTO $destination;` saved to `%LOCALAPPDATA%\PictureOrganizer\backups\catalog-backup-yyyyMMdd-HHmmss-fff.db`.
- **Metadata Exports:** Human-readable JSON export format (`CatalogExportData`) saved to `%LOCALAPPDATA%\PictureOrganizer\exports\catalog-export-yyyyMMdd-HHmmss-fff.json` containing libraries, media items, tags, album memberships, and OCR transcriptions.
- **Overwrite policy:** both operations only create *new* files. Default names carry a
  millisecond timestamp and are suffixed (`…-1.db`) until free; a custom destination that
  already exists is rejected with an "already exists" error and left byte-for-byte intact.
  Exports use `FileMode.CreateNew`, so a truncated file can never be observed.

## Planned (not yet created)
job_item, scan_item_warning, recognition_model, application_setting, ai_analysis. Tables appear
only with their milestone.

