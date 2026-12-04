# 0049. Append-Only Organizer Operation Journal

- **Status:** Accepted
- **Date:** 2026-11-13
- **Milestone:** 41

## Context

Durable rule 8 in `docs/security-and-privacy.md` requires that any file mutation be preceded by
a preview and user confirmation and be recorded in an operation journal. The organizer already
had the first two: `CreatePlanAsync` is a dry run and `OrganizePage` shows the plan before the
user starts a run. What was missing was persistence: after a run, nothing on disk or in the
catalog recorded which copies were made, where they went, or why one failed. Restarting the
application lost the only evidence.

The organizer is copy-only by design. It never renames, moves, rotates, rewrites metadata, or
deletes an original, so a journal row can never describe an altered photograph.

## Decision

1. **Append-only table.** Migration `0021_file_operations` adds:

   | Column | Notes |
   |---|---|
   | `id` | INTEGER PK |
   | `occurred_at_utc` | when the copy attempt finished |
   | `outcome` | CHECK (`Copied`, `ConflictCopied`, `Failed`) |
   | `source_path` | the cataloged original that was read |
   | `destination_path` | the file written, or the attempted target when it failed |
   | `file_size_bytes` | size recorded in the catalog for the source |
   | `media_item_id` | FK → `media_item(id) ON DELETE SET NULL` |
   | `error` | exception message for `Failed`, otherwise NULL |

   Index: `(occurred_at_utc DESC, id DESC)` for the bounded newest-first query.
   `IFileOperationRepository` exposes only `AddAsync` and `GetRecentAsync`; there is no update
   or delete path, deliberately. A journal that can be rewritten is not a journal.

2. **Only real filesystem work is journaled.** A row is written for each copy that actually
   ran: `Copied` (free path), `ConflictCopied` (a different file occupied the path, so the
   copy landed under a numeric suffix), and `Failed` (the copy threw and the run stopped).
   Byte-identical skips and sources that disappeared before the copy are not journaled, so
   re-running a completed export does not grow the table without bound.

3. **Auditing never causes data loss.** The row is inserted *after* the bytes are on disk.
   `RecordOperationAsync` catches every journal exception, logs a warning, and lets the run
   continue; a journal outage can never turn a completed copy into a failed run. The insert
   intentionally does not take the run's cancellation token, so a copy that finished just
   before a cancel is still recorded.

4. **Visible history.** `OrganizeViewModel.RecentOperations` loads the 25 newest rows during
   `InitializeAsync` and reloads them in the `finally` of a run (success, failure, or cancel).
   `OrganizePage` shows them in a journal card with outcome, source, destination, and size; a
   read failure is logged and leaves the page usable with an empty list.

## Consequences

- **Positive:** every copy the application performs is now persistent evidence, satisfying
  rule 8 end to end. Failures keep the exception text, which makes "why did the export stop?"
  answerable after a restart. Conflict renames are visible as such rather than inferred from
  a suffixed file name. Cross-session history is available because the journal lives in the
  catalog database.
- **Negative / Trade-offs:** the journal grows by one small row per copied file. A 100k-photo
  export writes 100k rows (tens of MB at most); the UI query is bounded and index-backed.
  No automatic pruning was added, because deleting audit rows is a data-retention decision
  that deserves its own ADR. Journal rows reference `media_item` but show paths, so the card
  remains meaningful even if a catalog row is later removed.
- **Explicitly out of scope:** per-file rollback/undo, journal export, retention policy, and
  journaling of non-organizer operations (backup, export, thumbnail writes). The table is
  named for file operations, but only the organizer uses it today.

## Amendment (ADR 0052, milestone 44)

Point 1 above describes the repository contract, and it still holds: `IFileOperationRepository`
has no update or delete method, and nothing prunes rows automatically. Retention is now an
explicit user action exposed through a separate `IFileOperationJournalService`: export every row
to CSV, and optionally clear every row after a confirmation dialog. The one `DELETE` lives in
that service, not in the repository.
