# ADR 0025: Background Job Queue Integration for OCR Indexing & Bulk Processing

Date: 2026-09-11
Status: Accepted
Milestone: 19

## Context

Milestone 18 operationalized offline optical character recognition (OCR) and FTS5 search indexing with on-demand extraction in the Details Panel.
Milestone 19 connects library-wide OCR indexing to the durable background job system (`IScanJobService` / `ScanJobService`), allowing users to trigger asynchronous bulk OCR indexing runs per library, view live progress on the Jobs page, recover jobs cleanly across application restarts, and cancel jobs cooperatively.

## Decisions

### 1. Database Migration 0014: Table Rebuild

SQLite cannot alter a CHECK constraint in place. Widening `background_job.kind` to include `'Ocr'` follows the established table rebuild procedure from ADR 0009 and migration 0005:
1. `CREATE TABLE background_job_new` with `CHECK (kind IN ('Scan', 'Thumbnails', 'Ocr'))`.
2. `INSERT INTO background_job_new SELECT * FROM background_job;`
3. `DROP TABLE background_job;`
4. `ALTER TABLE background_job_new RENAME TO background_job;`
5. Re-create index `idx_background_job_status_queued`.

### 2. Core Abstractions & Entities

- Added `BackgroundJobKind.Ocr` to `BackgroundJob.cs`.
- Extended `IScanJobService` with `Task<BackgroundJob> EnqueueOcrAsync(long libraryId)`.

### 3. Background Job Execution (`ScanJobService`)

- Constructor optionally accepts `IOcrIndexer? ocrIndexer = null`.
- When an `Ocr` job is dequeued by the single-consumer processing loop:
  - Validates indexer availability (fails gracefully if indexer is null).
  - Bridges `OcrIndexProgress` reports to `ScanProgress` to update `files_processed` and `files_total` and fire `ScanProgressChanged`.
  - Executes `ocrIndexer.IndexLibraryAsync(library.Id, progress, cancellationToken)`.
  - On success, marks job as `Completed` with total indexed + reused files count.
  - If the model pack is missing, sets status to `Failed` and records `outcome.ModelUnavailableReason` in `last_error` without crashing or throwing uncaught exceptions.

### 4. UI Integration

- In `LibraryViewModel`, added `IndexOcrCommand` which queues an OCR background job and reports feedback.
- In `LibraryPage.xaml`, added "Index Text (OCR)" button next to "Build Thumbnails".
- In `OnJobUpdated`, mapped `BackgroundJobKind.Ocr => "OCR text indexing"`.
- Jobs page displays the new job kind and tracks live progress.

## Consequences

- Users can trigger bulk OCR processing across entire libraries in the background.
- Processing remains 100% offline, local on CPU, idempotent, and non-destructive.
- Stale running jobs from interrupted application runs recover to `Failed` automatically on startup.
