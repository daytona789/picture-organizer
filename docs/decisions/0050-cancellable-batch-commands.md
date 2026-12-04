# 0050. Cancellable Basket-Wide Batch Commands

- **Status:** Accepted
- **Date:** 2026-11-13
- **Milestone:** 42

## Context

Milestone 37 added basket-wide batch commands: favorite, rating, tag, and add-to-album across an
arbitrary multi-selection. Each command resolved the selection into ids and handed them to one
repository call. Two problems followed from that:

1. **No way out.** On a large selection the write plus the per-item read-back refresh could run
   for a noticeable time with no user control. The floating bar also kept every other batch
   control enabled, so a second command could stack on top of the first, interleaving two
   write/refresh cycles over the same tiles.
2. **Undefined cancellation semantics.** The repository bulk methods already took a
   `CancellationToken` and wrapped their rows in one transaction, but nothing passed a token in,
   and there was no agreed answer to "what does cancelling mean here?".

The data-safety rules made the second point the important one: a user who cancels must be told
the truth about whether photos changed.

## Decision

1. **One batch at a time.** `PagedTileBrowserViewModelBase` gains `IsBatchRunning`, `IsBatchIdle`,
   and a private `CancellationTokenSource`. `BeginBatch` is the only way to start a batch and
   `CompleteBatch` runs in a `finally`. Every batch command's `CanExecute` requires
   `!IsBatchRunning`, and each method re-checks it on entry, because
   `IAsyncRelayCommand.ExecuteAsync` does not consult `CanExecute`. While a batch runs the batch
   controls are wrapped in a `StackPanel` bound to `IsBatchIdle`, and the floating bar stays
   visible (`IsMultiSelectActive` includes `IsBatchRunning`) so the Cancel button cannot be
   hidden mid-operation.

2. **Cancellation is cooperative and phase-aware.** The token goes into the single atomic
   repository write. Two phases therefore exist:

   | Phase | Cancel outcome |
   |---|---|
   | write in flight, not yet committed | transaction rolls back; **no photos changed** |
   | write committed, read-back refresh in progress | attributes are durably applied; the view is only partly synced |

   `RefreshItemsAsync` checks the token between items, so the refresh loop stops promptly without
   interrupting a tile update mid-flight. `ReportBatchCancelled(itemCount, writeCommitted)` maps
   the two cases to distinct status messages rather than one vague "cancelled".

3. **Cancelling is never destructive.** No rollback is attempted after a commit, no compensating
   write is issued, and no row is deleted. The commit is the point of no return by design: a
   compensating undo would be a second mutation that the user did not ask for.

4. **A cancelled tag batch may leave an empty tag.** Tag creation happens before assignment, so
   cancelling between the two can leave a tag with no members. It is deliberately kept — this
   application never deletes user-visible data automatically — and the write-phase message says
   "no photos were changed" rather than "nothing changed" to stay accurate.

5. **Tests use gates, not sleeps.** `InMemoryMediaItemRepository.BeforeSetFavoritesAsync` and
   `FakeGalleryQuery.BeforeFindDetailAsync` let a test hold the write or the refresh open, cancel
   through the real `CancelBatchCommand`, and then release. This verifies both phases without
   timing assumptions.

## Consequences

- **Positive:** a long batch is interruptible and the user is told exactly what happened.
  Overlapping batches are impossible. Rollback of the uncommitted write is free, because it is
  the transaction the repository already used. The Ctrl-free `SelectAll`/`ClearSelection` and
  single-tile editing paths are unaffected.
- **Negative / Trade-offs:** the four command bodies gained try/catch/finally structure, and the
  view model is now the owner of a disposable token source. Cancelling cannot stop a SQLite
  statement that is already executing; it takes effect at the next checkpoint (before the
  commit, or before the next refreshed item), which is the only honest granularity available
  without killing work mid-row.
- **Explicitly out of scope:** progress percentages inside a batch, cancel for per-tile editing
  (single favorite/rating/tag stay instant), cancel for scanner or organizer runs (they have
  their own cancellation), and any form of automatic undo.
