# 0048. Deterministic Test Progress and Timeouts

- **Status:** Accepted
- **Date:** 2026-11-12
- **Milestone:** 40

## Context

While validating milestone 39, the full solution run failed twice with a different test
each time:

- `MediaProcessingServiceTests.ProcessLibraryAsync_reports_immediate_resumption_progress_when_already_up_to_date`
  asserted `NotEmpty(reported)` immediately after `await ProcessLibraryAsync(...)`.
- `ScanJobServiceTests.Vision_job_can_be_cancelled_while_paused` exceeded its five-second
  polling deadline.

Both passed in isolation and in every subsequent run. Root causes:

1. `Progress<T>` posts each report to the `SynchronizationContext` captured at construction.
   Under xUnit that is `AsyncTestSyncContext`, so reports are queued rather than run inline.
   A test continuation and a queued report race, and under load the continuation can win —
   the assertion then sees an empty (or partial) list. Two tests already worked around this
   with `await Task.Delay(50)`, which is a guess, not a synchronization primitive.
   `FileSystemLibraryScannerTests` even relied on a comment claiming `Progress<T>` "runs
   inline here (no sync context in tests)", which is not true under xUnit.
2. The job-queue tests bound asynchronous transitions with five-second deadlines. When the
   Core, App, and Infrastructure test processes run concurrently (plus Magick/ONNX work in
   the same assembly), a scheduling stall can exceed five seconds even though the code is
   correct. One test additionally used `Task.Delay(50)` to guess when a pause wait had been
   entered.

## Decision

1. **Synchronous capture.** Added `CollectingProgress<T>` (thread-safe `ConcurrentQueue`,
   optional inline callback) to `tests/PictureOrganizer.Infrastructure.Tests`. Every test that
   observes progress now uses it instead of `Progress<T>`:
   media processing, organizer, library scanner (including the cancellation-during-progress
   test), duplicate scanner, similarity scanner, and the vision batch indexer. The service
   under test is unchanged; only the test-side transport is synchronous.
2. **No sleeps as synchronization.** The two `Task.Delay(50)` workarounds were removed. The
   pause test now signals a `TaskCompletionSource` immediately before entering the pause wait
   and cancels only after that signal; cancellation is token-based, so it is observed whether
   the wait was entered just before or just after `CancelAsync`.
3. **Load-tolerant, still-failing bounds.** `ScanJobServiceTests` uses one
   `TestTimeout = 15 s` constant for polling and gate waits. Passing tests return as soon as
   the condition holds; a genuine hang still fails, with no unbounded waits anywhere.

## Consequences

- **Positive:** the suite is deterministic with respect to progress reporting; no test sleeps
  on a callback anymore. Repeated full-solution runs pass under concurrent load. Test intent
  is clearer: synchronous progress collection is exactly what a fake `IProgress<T>` should do.
- **Negative / Trade-offs:** `CollectingProgress<T>` bypasses `Progress<T>`'s marshalling, so
  the tests no longer incidentally cover the framework's context posting (the application
  still uses `Progress<T>` in ViewModels, where UI-thread marshalling is the point).
  Fifteen seconds is a coarse bound: a regression that hangs a transition is caught later
  than before, but the test suite never hangs indefinitely.
- **Explicitly out of scope:** replacing `Progress<T>` in the application, an xUnit
  `SynchronizationContext` fixture, and retry policies for integration tests that require
  external model packs.
