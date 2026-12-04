# ADR 0013: Exact duplicate detection
## Context
Milestone 8 adds exact-duplicate detection per library: files whose bytes are
identical, grouped for human review. Product rules apply in force: originals are
sacred — detection is strictly observational, nothing is ever deleted automatically,
and there is deliberately no delete button on this page yet.

## Decision

### Pipeline
1. **Size grouping (SQL):** candidates are Present, processable-extension files whose
   `file_size_bytes` collides with at least one other file. A new index on
   `media_item(file_size_bytes)` keeps this cheap; everything else is excluded without
   I/O.
2. **Hashing:** SHA-256 streamed over candidate files via `File.OpenRead` (read-only).
3. **Grouping:** equal hashes form groups ordered by recoverable bytes first.

### Hash cache (`content_hash`, migration 0008)
- One row per media item: `sha256_hex` plus `file_size_bytes`/`last_write_time_utc`
  staleness stamps and `hashed_at_utc` — same model as media_metadata/thumbnails.
- Freshness is judged against the **live file** (stat call), not the catalog snapshot:
  users edit or replace photos outside the app between rescans, and a stale cache
  would silently report wrong duplicates. Unchanged files are never re-read.
- Hashes are stored incrementally during a scan, so an interrupted scan resumes
  nearly for free.
- SHA-256 collision risk is negligible for this purpose; size pre-grouping bounds cost.

### Not a background job
Duplicate scans run on demand inside the app with live progress and a cancel button,
not through the persistent job queue. Rationale: results are derived review data, not
authoritative catalog state; the hash cache already provides resume-after-restart;
and avoiding a third `background_job` CHECK-constraint table rebuild keeps migration
history simple. If future milestones need scheduled dedup passes, revisit.

### Review UX
Each group shows member count, per-file size, wasted bytes, short hash, and member
cards (thumbnail, name, folder, size, capture date) so the user can decide what to do
outside the app. Resolution actions (safe delete with recycle-bin semantics) are
deferred to the reviewed file-operations milestone and will require explicit user
confirmation per group — never automatic.

## Consequences
- Perceptual/similar images are out of scope here (milestone 9).
- Files that vanished from disk count as "skipped" and are reported, not reconciled;
  Missing-status reconciliation remains the scanner's job.
- Groups are recomputed per run from cached hashes — no persisted "group" entities.

## Revisit conditions
- Scheduled/background dedup → move into the job queue (with kind-table rebuild).
- User demand for mid-file substring search analog ("same image resized") → milestone 9.
