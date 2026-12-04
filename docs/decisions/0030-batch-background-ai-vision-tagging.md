# ADR 0030: Batch Background AI Vision Tagging

Date: 2026-09-14
Status: Accepted
Milestone: 24

## Context

Milestone 12 and 13 operationalized the local vision-language AI assistant (LM Studio, e.g. Qwen2.5-VL) for single-picture on-demand caption and tag suggestions in the Details Panel.
Milestone 24 integrates local vision AI into the durable background job subsystem (`IScanJobService` / `ScanJobService`), allowing users to trigger asynchronous bulk AI vision tagging runs across libraries, monitor live progress on the Jobs page, recover jobs safely across application restarts, cancel jobs cooperatively, and review generated tags and captions in one click.

## Decisions

### 1. Database Migration 0016: Table Rebuild

SQLite cannot alter a CHECK constraint in place. Widening `background_job.kind` to include `'Vision'` follows the established table rebuild procedure from ADR 0009, ADR 0025, and migrations 0005/0014:
1. `CREATE TABLE background_job_new` with `CHECK (kind IN ('Scan', 'Thumbnails', 'Ocr', 'Vision'))`.
2. `INSERT INTO background_job_new SELECT * FROM background_job;`
3. `DROP TABLE background_job;`
4. `ALTER TABLE background_job_new RENAME TO background_job;`
5. Re-create index `idx_background_job_status_queued`.

### 2. Core Abstractions & Contracts

- Added `BackgroundJobKind.Vision` to `BackgroundJob.cs`.
- Extended `IScanJobService` with `Task<BackgroundJob> EnqueueVisionTaggingAsync(long libraryId)`.
- Created `IVisionBatchIndexer` in `PictureOrganizer.Core.Abstractions`:
  - Defines `VisionBatchProgress(int FilesProcessed, int FilesToProcess, int SuggestionsCreated)`.
  - Defines `VisionBatchResult(int FilesIndexed, int FilesReused, int SuggestionsCreated, string? ModelUnavailableReason)`.
  - Exposes `ProcessLibraryAsync` and `ProcessAllAsync`.

### 3. Background Job Execution (`ScanJobService` & `SqliteVisionBatchIndexer`)

- `ScanJobService` optionally accepts `IVisionBatchIndexer? visionIndexer = null`.
- When a `Vision` job is dequeued by the single-consumer processing loop:
  - Validates indexer availability (fails gracefully if indexer is null or LM Studio is offline/unselected).
  - Bridges `VisionBatchProgress` reports to `ScanProgress` to update `files_processed` and `files_total` and fire `ScanProgressChanged`.
  - Executes `visionIndexer.ProcessLibraryAsync(library.Id, progress, cancellationToken)`.
  - On success, marks job as `Completed` with total indexed + reused files count.
  - If the server or model is unavailable or disconnected during processing, fails gracefully with the unavailable reason recorded in `last_error`.

### 4. Incremental Processing & Data Safety

- `SqliteVisionBatchIndexer` checks if a photo already has rows in `vision_suggestion`. Already-analyzed photos are counted as reused and skipped. This ensures interrupted or resumed batch jobs don't re-run expensive AI inference on already processed photos.
- Following Rule 2 and `docs/local-ai.md`, original photographs are never modified. Previews are generated as stripped temporary JPEGs and deleted after use.
- Suggestions are strictly saved as `Pending` rows in `vision_suggestion` — they are never automatically written into the permanent tag catalog.

### 5. UI Integration & Bulk Review

- In `LibraryViewModel`, added `IndexVisionCommand` which queues a Vision background job and provides status feedback.
- In `LibraryPage.xaml`, added "AI Vision Tagging" button next to "Index Text (OCR)".
- In `OnJobUpdated`, mapped `BackgroundJobKind.Vision => "AI vision tagging"`.
- Jobs page displays the new job kind and tracks live progress.
- In `PagedTileBrowserViewModelBase` and `GalleryPage.xaml`, added `AcceptAllSuggestionsCommand` and `RejectAllSuggestionsCommand` ("✓ Accept all" / "✕ Dismiss all"), providing one-click approval/rejection of pending suggestions for the selected photo.

## Consequences

- Users can process large photo folders in the background using local offline vision AI.
- The workflow remains 100% offline, local on loopback, and advisory-only.
- Interrupted jobs recover cleanly to `Failed` on startup and resume seamlessly on the next run without duplicating work.
