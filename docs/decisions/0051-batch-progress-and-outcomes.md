# 0051. Batch Progress and Per-Photo Outcome Reporting

- **Status:** Accepted
- **Date:** 2026-11-13
- **Milestone:** 43

## Context

Milestone 42 made basket-wide batches cancellable but left them opaque: while a batch ran the
bar showed only a static "N selected", and the final status line counted the *requested* photos,
not the ones that actually changed. Two real cases were therefore invisible:

- A batch tag or add-to-album on photos that already had the tag or were already in the album
  reported success for every photo, even though only some rows changed. `INSERT OR IGNORE`
  swallowed the difference.
- A batch whose write succeeded but whose read-back failed reported a generic "see logs" error,
  and one unreadable projection aborted the refresh of every remaining tile.

The bulk repository methods already executed one statement per id inside a single transaction,
so the rows-affected count per id existed; nothing surfaced it.

## Decision

1. **Bulk writes return per-id outcomes.** `BulkWriteResult(ChangedIds, SkippedIds)` (Core) is
   now the return value of `SetFavoritesAsync`, `SetRatingsAsync`, `AssignToMediaItemsAsync`,
   and `AddItemsAsync`. Both lists preserve request order and together always describe the
   request. No signature gained an `out` parameter, no count-only overload was added, and the
   atomicity contract is unchanged: one transaction, one commit, all or nothing.

   | Operation | `ChangedIds` | `SkippedIds` |
   |---|---|---|
   | favorites / ratings | row existed and was updated | id no longer in the catalog |
   | tag assignment | new membership inserted | already tagged, or id unavailable |
   | album add | new membership inserted | already a member, or id unavailable |

   `INSERT OR IGNORE` cannot distinguish "already a member" from "foreign key ignored", so the
   reported reason for those two operations is deliberately stated as a disjunction. Reporting
   a single cause would be a claim the data layer cannot support.

2. **Progress is honest about the phases.** The write is one atomic transaction, so chunked
   per-row commits were rejected — they would trade the rollback guarantee from ADR 0050 for a
   smoother bar. Instead the bar has two phases:

   | Phase | Bar | Text |
   |---|---|---|
   | atomic write | indeterminate | "Applying the change to N photos…" |
   | read-back refresh | determinate, one step per photo | "Refreshing 7 of 40…" |

   `BatchTotal`, `BatchProcessed`, `IsBatchWritePhase`, `BatchProgressText`, and
   `BatchOutcomeText` are view-model properties; both tile pages bind the same bar.

3. **One unreadable projection no longer hides the batch.** `RefreshBatchItemsAsync` catches
   exceptions per item (cancellation excepted), logs a warning with the media-item id, counts
   the item, and continues. The final status appends "M tile(s) not refreshed — see logs."

4. **Counts in the status line, names in the bar.** The status line reports how many photos
   changed and how many were skipped or not refreshed. `BatchOutcomeText` adds up to three file
   names per group ("Skipped: a.jpg, b.jpg (+2 more)") so the user can find the exceptions
   instead of only counting them. Names are snapshotted at batch start so mid-run selection
   changes cannot rewrite history. The outcome line persists after the run (readable while the
   selection is still active) and is cleared when the selection empties or a new batch starts.

5. **"Nothing changed" is a distinct outcome.** When every requested photo is skipped, the
   status says so instead of "Tagged 0 item(s)".

## Consequences

- **Positive:** the user learns whether a batch actually changed anything and which photos are
  exceptions. Skipped rows are provably not failures. A single bad row no longer costs the
  refresh of the rest. The four interface changes are contained (three SQLite repositories,
  three test fakes, one view-model call site) and buy exact counts with no extra queries.
- **Negative / Trade-offs:** `IReadOnlyList<long>` allocations per batch write — bounded by the
  selection size and negligible next to the write itself. Favorites and ratings still count a
  row as "changed" when the stored value was already the requested one, because SQLite does;
  distinguishing that would need a read per row, which was not worth the cost. Tag and album
  skips cannot name the cause.
- **Explicitly out of scope:** per-photo retry of skipped items, a scrollable result list (the
  bar shows counts plus three names; the log has the rest), progress during the atomic write,
  and batch undo.
