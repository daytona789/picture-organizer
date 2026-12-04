# 0052. Operation-Journal Retention: Never Automatic, Export First, Clear Explicit

- **Status:** Accepted
- **Date:** 2026-11-13
- **Milestone:** 44

## Context

`file_operation` grows by one row per organizer copy (ADR 0049). A 100k-photo export writes
100k rows. ADR 0049 deliberately left retention out of scope and the repository exposes only
`AddAsync` and `GetRecentAsync`, so today there is no way to see how large the journal has grown
and no way to act on it. "Never prunes" was a side effect of the design, not a decision anyone
had made after weighing the alternatives.

Two constraints shape the decision:

- Durable rule 8 requires an operation journal. Silently discarding audit rows would weaken the
  exact guarantee the journal exists to provide.
- Durable rule 4 and the data-safety rules forbid automatic deletion: nothing in this
  application removes user data because a timer, a size cap, or an age threshold said so.

## Decision

1. **The journal is never pruned automatically.** No age window, no row cap, no background
   trim, no optimization pass that touches `file_operation`. Retention is a user decision, not
   a housekeeping side effect. The only way rows disappear is the explicit action in point 4.

2. **Growth is visible.** The Organize page shows the total row count next to the retention
   buttons. The bounded 25-row list from ADR 0049 stays as-is; the count comes from
   `IFileOperationJournalService.CountAsync`.

3. **Export before deletion, in a portable format.** `ExportCsvAsync` streams every row, oldest
   first, to a UTF-8 CSV (with BOM so Excel reads paths correctly) in the exports directory, or
   to a user-supplied path. Fields follow RFC 4180: quote on comma/quote/line break and double
   inner quotes, so Windows paths and exception text cannot shift columns. The file is opened
   with `FileMode.CreateNew` through the same overwrite guard as backups and metadata exports
   (ADR 0047): an existing file is a conflict, never a truncation. A failed write deletes only
   the partial file that call created.

4. **Clearing is one explicit, confirmed action.** A single `DELETE FROM file_operation` runs
   only after the user confirms a dialog that names the row count and states what is *not*
   affected: copied files, original photos, and catalog rows are untouched. The view owns the
   confirmation (`OrganizePage` code-behind); the view model owns the call.

5. **No selective deletion.** There is no "delete this row", no "delete failed rows", and no
   import/merge. The journal is evidence, and a partial-delete surface invites exactly the
   tampering an audit trail is meant to detect. Users who want to keep history export it
   first — that is what export is for.

6. **The repository keeps its append-only contract.** `IFileOperationRepository` still has no
   update or delete method. The `DELETE` lives in `IFileOperationJournalService` (Core) /
   `FileOperationJournalService` (Infrastructure), which is the single retention entry point and
   is not used anywhere else.

## Consequences

- **Positive:** the growth curve is visible and actionable, and the software never discards
  audit rows on its own. Evidence can be preserved in a file that opens in any spreadsheet
  before it is cleared. The overwrite guard is now shared code, so backups, metadata exports,
  and journal exports cannot drift apart. No schema change or migration was needed.
- **Negative / Trade-offs:** clearing is all-or-nothing, so a user who wants "everything except
  the failed copies" must filter the exported CSV. The CSV contains absolute file paths and
  exception text — private data that stays local by construction but must be handled as
  sensitive by the user who exports it. The journal still has no compression or archival, so a
  very large export produces a proportionally large CSV.
- **Explicitly out of scope:** automatic archival or rotation, age/size-based trimming,
  compressing or encrypting exports, importing an export back into the catalog, and any
  logging of exported paths (they are user data, not application telemetry).
