# 0046. Catalog Data-Layer Performance Pack

- **Status:** Accepted
- **Date:** 2026-11-05
- **Milestone:** 38

## Context

A performance audit of the mature catalog (post-milestone 37) identified a set of
compounding hot-path costs in the SQLite data layer, most visible on 100k+ photo
libraries:

1. **Connection churn.** Every repository call opened a brand-new `SqliteConnection`
   with `Pooling = false`, re-running 4 PRAGMA statements per open. 100+ call sites,
   6–10 repository calls per processed item, plus one commit per file during scans —
   and because Microsoft.Data.Sqlite's internal statement cache is per-connection,
   no SQL ever stayed parsed.
2. **Unindexable page sorts.** Every gallery/search/person/places/organizer pager
   ordered on the joined `media_metadata.date_taken_utc`, forcing a temp-B-tree sort
   of the entire filtered library on every page request, plus a `COUNT(*)` re-scan of
   the same filter per page turn. The dominant predicate pair `(library_id, status)`
   was reachable only through a `UNIQUE(library_id, normalized_path)` prefix.
3. **One autocommit per file.** `FileSystemLibraryScanner` wrote one transaction per
   catalogued file (insert, observation, missing-status) — 100k transactions for a
   first scan of a 100k library. Vision suggestion replacement ran its DELETE +
   per-tag INSERTs autocommit, and `AlbumRepository.AddItemAsync` opened two
   connections (a `FindByIdAsync` guard in its own connection, then the insert).
4. **Two-flight id fetches.** Eight insert paths did `INSERT` followed by
   `SELECT last_insert_rowid()` — a second roundtrip for a value the insert could
   return itself.
5. **Per-item progress cost.** The multithreaded metadata/thumbnail pipeline
   (`MediaProcessingService`, DOP 2–8) reported unthrottled per-item progress, each
   report costing a dispatcher post plus a queued `background_job` UPDATE.

Constraints (unchanged, per durable rules): no new dependencies, explicit parameterized
SQL only (ADR 0006), resumable/idempotent scanning semantics (ADR 0007/0040), and
"Missing is not deleted" observability.

## Decision

1. **Pooling on.** `SqliteCatalogDatabase.OpenConnection()` no longer sets
   `Pooling = false`; the PRAGMA application stays unconditional so every logical
   open — pooled or fresh — gets the documented profile
   (`foreign_keys ON`, `WAL`, `synchronous NORMAL`, `busy_timeout 5000`). Tests already
   clear pools (`SqliteConnection.ClearAllPools()`) before deleting fixture files.
2. **Capture-date denormalization (migration 0020).** `media_item.capture_date_utc`
   mirrors `media_metadata.date_taken_utc` via two triggers
   (`AFTER INSERT`, `AFTER UPDATE OF date_taken_utc`) plus a one-time backfill.
   `media_metadata` remains the source of truth; writers need no changes.
3. **Index redesign (migration 0020).**
   - `idx_media_item_library_status_date (library_id, status, capture_date_utc DESC, id DESC)`
     covers the dominant filter + full ORDER BY of the pagers, so page queries ride an
     ordered index scan instead of sorting the library.
   - Pagers switched to `ORDER BY m.capture_date_utc DESC, m.id DESC` — semantically
     identical to the previous "dated newest-first, undated last" shape (DESC puts
     NULLs last), and to `ASC` for the organizer (NULLs first).
   - `idx_album_item_album_added (album_id, added_at_utc DESC, media_item_id DESC)`
     covers album member paging.
   - Dropped provably redundant single-column indexes: `idx_album_item_album`,
     `idx_person_face_person`, `idx_media_item_library_id` (each a prefix of a
     stronger UNIQUE/PK constraint).
   - The file organizer no longer joins `media_metadata` at all: candidates read the
     denormalized column, removing the join entirely from those bulk queries.
4. **Batched scanner writes.** `IMediaItemRepository` gained
   `AddRangeAsync`, `RecordObservationsAsync`, `SetStatusesAsync` (new
   `MediaObservation` entity; each transactional + parameter-reuse, retry-safe because
   re-scans re-add idempotently through the unique path constraint). The scanner
   accumulates and flushes every 256 files, reconciles missing files in one batched
   status write, and a crash loses at most one batch to the same resumable scan.
5. **Single-flight ids.** `INSERT … RETURNING id` everywhere the insert's rowid is
   consumed (media item, library, scan generation, background job, album, tag, person,
   smart-album create/with-items/import). The shared `ReadLastInsertRowIdAsync`
   helpers were deleted.
6. **Local transaction repairs.** `SqliteVisionSuggestionRepository.ReplacePendingAsync`
   wraps its DELETE + inserts in one transaction; `AlbumRepository.AddItemAsync`
   performs its smart-album/unknown-album guard and insert over one connection instead
   of detouring through `FindByIdAsync`.
7. **Throttled processing progress.** `MediaProcessingService` reports every 128th
   item and the final item (matching the scanner's interval), replacing per-item
   dispatcher posts plus queued `background_job` UPDATEs.

## Consequences

- **Positive:**
  - Page turns over a 100k library stop temp-sorting the whole library; the benchmark
    harness (`CatalogPerformanceTests`) demonstrates large page-query headroom.
  - First scan writes collapse from one commit per file to one per batch chunk.
  - Insert id fetches halve their roundtrips; pooled connections make every
    repository call cheaper and re-enable statement caching.
  - No application behavior change: all previous tests pass unchanged; ordering is
    provably equivalent.
- **Negative / Trade-offs:**
  - `media_item.capture_date_utc` is derived state; correctness depends on the
    migration-0020 triggers staying in place (protected by a dedicated behavioral
    test asserting insert+update sync).
  - Batched ingestion means an interrupted scan can lose up to one 256-item chunk of
    catalog rows; the next scan re-adds them (unchanged totals, slightly shifted
    `date_added_utc`). This was already true of unflushed progress and is within the
    documented resumability contract.
  - `AddRangeAsync` raises the raw `SqliteException` (not `DuplicateEntityException`)
    on unexpected duplicate paths because the scanner pre-filters duplicates; the
    batch aborts atomically either way.
- **Explicitly out of scope:** keyset pagination for OFFSET-heavy deep pages, FTS
  MATCH-as-driver query rewrites, Places N+1 batching, favorites/rating filter
  indexability, and AI-pipeline optimizations (OCR tensor churn, ONNX batching,
  indexer parallelism, thumbnail decode-once). These remain the highest-ranked items
  of the optimization report that motivated this milestone ((scanner/thumbnail pack B,
  AI pack C, hygiene pack D)).
