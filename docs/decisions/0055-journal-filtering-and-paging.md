# 0055. Journal Filtering and Paging

- **Status:** Accepted
- **Date:** 2026-11-27
- **Milestone:** 47

## Context

The Organize page showed only the newest 25 journal rows, and verification (ADR 0053) reported
findings across the newest 200. Anything older than 25 rows — most of a large run — could not be
seen or acted on, and a user who only cared about failed copies had to scan a mixed list. The
retention controls (ADR 0052) and verification were already in place; what was missing was the
ability to *reach* rows.

Constraints:

- **Read-only.** Reaching a row must not change retention. Filtering is a view concern; it must
  not enable selective deletion (ADR 0052 rule 5).
- **Bounded memory.** The catalog can hold hundreds of thousands of journal rows; the page must
  never load them all.
- **Honest counts.** "25 of 130" requires the total for the *filter*, not for the page, and not
  for the whole table when a filter is active.

## Decision

1. **Server-side paging with a filter-aware total.** `IFileOperationRepository.GetPageAsync(offset,
   limit, outcome?)` returns one newest-first page plus `TotalCount` for the same filter, in two
   statements against the same connection. The filter is a closed enum, so the `WHERE` clause is
   chosen from a constant rather than built from user text.

2. **One filter dimension: outcome.** `JournalOutcomeFilter` (All / Copied / Conflict copied /
   Failed) maps to `FileOperationOutcome?`. `All` sends no filter. Nothing filters on paths,
   dates, or verification status: those would need either user text in SQL or a filesystem scan
   per page.

3. **Fixed page size of 25**, matching the previous list length so the card does not change
   height. `‹ Newer` / `Older ›` move one page and are disabled at the ends and while a load is in
   flight. A page that becomes invalid (a clear, or a filter that now matches fewer rows) is
   clamped back to the last real page and reloaded once.

4. **Filtering restarts at the newest page.** Changing the filter resets the index to zero, so a
   user never lands on page 4 of a set they have not seen from the top. The load started by the
   filter change is exposed as `JournalLoad` so callers and tests can await it instead of sleeping.

5. **Every load invalidates the row selection and the verification banner**, because a page change
   hides the selected row and a sweep describes a snapshot that may no longer be on screen.

6. **The retention count stays whole-journal.** `JournalEntryCount` still comes from
   `IFileOperationJournalService.CountAsync`, so the retention buttons describe the table, not the
   filter. Export and clear remain all-or-nothing (ADR 0052).

## Consequences

- **Positive:** Every journal row is reachable, failed copies can be isolated in one click, and
  the page still issues two small queries per view instead of loading the table. Paging is covered
  by repository tests and page-index tests without any filesystem dependence.
- **Negative / Trade-offs:** The card gained a filter ComboBox and a paging row. `Export CSV`
  still writes the *whole* journal even when a filter is active — deliberate, so an export is
  never a partial audit trail, but it can surprise a user who expects the visible rows.
  Verification continues to cover the newest 200 rows regardless of the filter (superseded by
  ADR 0056, which verifies the rows in view instead).
- **Explicitly out of scope:** text/path search, date-range filters, sorting by other columns,
  filtering by verification status (it would need a filesystem pass per page), filtered export,
  and any per-row or per-filter deletion.

## Related

- ADR 0049 (append-only journal), ADR 0052 (retention), ADR 0053 (verification), ADR 0054 (row actions).
