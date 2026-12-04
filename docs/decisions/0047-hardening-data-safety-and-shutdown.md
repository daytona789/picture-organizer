# 0047. Data-Safety and Shutdown Hardening

- **Status:** Accepted
- **Date:** 2026-11-12
- **Milestone:** 39

## Context

A post-milestone-38 integrity audit of the mature application found four defects that
each violated a durable rule or could lose user-visible state:

1. **Size is not identity (organizer).** `SqliteFileOrganizerService` marked a destination
   as "identical" when its byte length matched the catalogued source size, then skipped
   the copy. Two different photographs with the same byte length (common for fixed-size
   exports, burst crops, and re-encoded JPEGs) would silently lose one of them from the
   organized output — the plan reported it as "already identical", so no copy and no
   conflict was ever shown.
2. **Maintenance could destroy an arbitrary file.** `CreateBackupAsync` deleted an
   existing custom destination before `VACUUM INTO`; `ExportMetadataAsync` opened it with
   `FileMode.Create`, truncating it before serialization. A caller that pointed either
   method at a pre-existing file (for example an original photograph picked by mistake)
   lost that file. Durable rule 2 says originals are sacred and nothing is deleted
   automatically.
3. **Shutdown deadlock.** `App.OnExit` ran on the WPF dispatcher and blocked it with
   `scanJobs.StopAsync().GetAwaiter().GetResult()`. `StopAsync` awaited without
   `ConfigureAwait(false)`, so its continuation was posted back to the now-blocked
   dispatcher: closing the window while a scan was live could hang the application
   permanently instead of persisting the job's terminal state.
4. **Stale selection races.** `OnSelectedTileChanged` fired four fire-and-forget loaders
   (`details`, `AI suggestions`, `faces`, `OCR`). They compared only the media-item id
   after each await, so a slow load for picture A that completed after the user left and
   re-selected A overwrote the newer panel state with older data.
   `LoadAiStateAsync` also had no `try`/`catch`, so a repository failure escaped as an
   unobserved task exception.

## Decision

1. **Content-verified organizer skips.** `CreatePlanAsync`/`ExecuteAsync` now compare the
   actual bytes of an existing destination against the source in 64 KiB pooled buffers
   (`FilesAreIdenticalAsync`). Length is only a fast pre-check; a same-size/different-content
   destination becomes a normal conflict, so the copy proceeds under a numeric
   suffix (`photo_1.jpg`) and the existing file is preserved. Unreadable, locked, or
   missing files are treated as "not identical" — never as proof of identity — and
   cancellation still propagates.
2. **Maintenance never replaces files.** A shared `ResolveDestinationPath` helper picks
   the destination: default names are timestamped and suffixed until free, while an
   explicit custom path is honoured only when it does not exist (parent directories are
   created). An existing target returns a failed `BackupResult`/`ExportResult` with a
   clear "already exists" message and its bytes untouched. Exports are written with
   `FileMode.CreateNew`; a partial export created by the failing call is removed again.
   Custom destinations remain supported (ADR 0026), but only as *new* files.
3. **Deadlock-free shutdown.** `ScanJobService.StopAsync` uses `ConfigureAwait(false)` on
   both awaits, so the drain never needs the dispatcher. `App.OnExit` additionally runs
   the stop on the thread pool with a bounded five-second wait, observes a late fault,
   and always continues to dispose the container — a wedged scan can no longer keep the
   process alive.
4. **Per-selection version guard.** `PagedTileBrowserViewModelBase` keeps a monotonic
   `_selectionVersion`, incremented on every selection change (including re-selecting
   the same picture). Each loader captures the version and drops its result unless
   `IsCurrentSelection(id, version)` still holds after every await. `LoadAiStateAsync`
   now catches and logs failures instead of letting them escape fire-and-forget.

## Consequences

- **Positive:**
  - The organizer can no longer claim "identical" for two different photographs, and no
    existing destination is ever overwritten by any maintenance or organize path.
  - The application exits even if a scan is mid-file, without hanging the UI.
  - Details, AI, face, and OCR panels can only show data for the picture that is
    actually selected, in the order the user selected it.
- **Negative / Trade-offs:**
  - Planning an organize run now reads both files whenever a destination exists and the
    sizes match. On large libraries this adds I/O proportional to the already-organized
    bytes; in exchange, correctness is no longer assumed from metadata.
  - A custom backup/export destination that already exists must be renamed by the caller.
    There is currently no UI that passes custom paths, so no user-facing flow regresses;
    a future "save as" dialog will need an explicit replace confirmation and its own
    decision record.
  - The five-second shutdown budget is a heuristic; a scan that needs longer is
    abandoned, and the next `StartAsync` recovery marks it "Interrupted by application
    shutdown" exactly as before.
- **Explicitly out of scope:** hash-based identity for catalog duplicate detection (the
  organizer's byte comparison is deliberately ephemeral and stores nothing), cancellation
  plumbing for the basket-wide batch commands, and pruning of AI suggestion rows.
