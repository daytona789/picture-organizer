# 0056. Verification Follows the Visible Rows

- **Status:** Accepted
- **Date:** 2026-11-27
- **Milestone:** 48

## Context

ADR 0053 made journal verification a bounded, newest-first sweep of 200 rows, and ADR 0055 added
outcome filtering and 25-row paging. The two features did not compose. A user could filter to
`Failed`, see three rows, press `Verify copies`, and receive a summary about 200 rows they were not
looking at — including rows from other outcomes and from pages the filter had hidden. Conversely,
a row visible on page 6 (older than 200) could never be verified at all. The summary claimed to
describe what was on screen, and did not.

The verification itself (`Inspect`) was already correct and strictly read-only: it stat-ed the
recorded destination, classified the result, and never wrote to disk or to the journal (ADR 0053
rule 2). Only the *selection* of rows was wrong.

## Decision

1. **The caller supplies the rows.** `IFileOperationJournalService.VerifyAsync(
   IReadOnlyList<long> operationIds)` replaces `VerifyRecentAsync(int limit = 200)`. The Organize
   page passes the ids of the rows it is currently showing, so the sweep always covers exactly the
   active filter and page. There is no implicit window and no hidden default.

2. **The service resolves ids in one bounded query.** Requested ids are de-duplicated and looked up
   with `WHERE id IN (...)`, chunked at 500 parameters per statement to stay under SQLite's bound
   limit. Rows are returned in the order the caller passed them; a size match is still never
   presented as identity (ADR 0053 rule 3).

3. **Rows that vanished mid-call are skipped, not invented.** If the journal is cleared between the
   page load and the sweep, the missing ids contribute nothing to the counts. The command is
   disabled while the visible page is empty, so there is no "verified 0 rows" banner.

4. **Verification is unavailable when there is nothing to check.** `VerifyJournalCommand` now gates
   on `RecentOperations.Count > 0` rather than on the whole-journal count, matching what the button
   does. Paging or filtering still clears the previous banner, so a stale summary is never shown
   next to different rows.

5. **The summary names its scope.** The headline reads `Checked N row(s) shown` instead of
   `Checked N recent row(s)`, and the clean detail line speaks about the rows checked rather than
   claiming every copy in the journal is intact.

## Consequences

- **Positive:** The number in the summary equals the number of rows the user can see. Filtering to
  `Failed` and verifying checks only failures. Every page is verifiable, so verification is no
  longer blind to older rows. The page still issues two small queries per sweep, and the
  read-only guarantee is unchanged.
- **Negative / Trade-offs:** Verification is now scoped to 25 rows by default, so checking the
  whole journal means walking pages — there is no "verify everything" action. That is deliberate:
  a full-table sweep would stat an unbounded number of files from the UI thread's command and
  reintroduce the responsiveness problem ADR 0053 bounded away. The service no longer has a
  "newest N" convenience method; callers must decide which rows they mean.
- **Explicitly out of scope:** verification results persisted to the journal, per-row verification
  status filters or columns, background/bulk verification, and hash-based identity checks.

## Related

- ADR 0049 (append-only journal), ADR 0052 (retention), ADR 0053 (read-only verification),
  ADR 0055 (filtering and paging).
