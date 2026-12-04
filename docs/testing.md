# Testing

Framework: xUnit with the Visual Studio Test SDK — visible in Test Explorer.

Rules:

- Tests must never touch the user's real photo collection. Use temp folders
  (`%TEMP%\po-tests-*`, cleaned up in `Dispose`) and repository-owned fixtures in `test-media/`.
- Fake clocks where time matters; fake filesystems only where they improve determinism.
- Integration tests for real filesystem behavior are welcome.
- WPF note: current tests exercise ViewModels/services only, so no STA requirement yet.
  If a future test instantiates WPF controls, use an STA-thread fixture (e.g., `[StaFact]`
  equivalent) rather than relying on ambient thread affinity.

## Determinism rules

- Collect progress with `CollectingProgress<T>`, never `Progress<T>`. `Progress<T>` posts to
  the captured synchronization context (xUnit installs one), so a report can still be queued
  when the awaited call returns and the assertion sees an empty list (ADR 0048).
- Never use `Task.Delay` to "wait for" a callback, a pause, or a job transition. Signal with a
  `TaskCompletionSource` from the code path that matters, or poll a durable state (the job row)
  with a bounded deadline.
- Give asynchronous transitions one generous bound (`ScanJobServiceTests.TestTimeout`, 15 s)
  rather than tight per-test timeouts; passing tests return immediately, while a real hang
  still fails.

## Categories (grow per milestone)

- [x] Path/profile resolution (Core)
- [x] Directory creation, idempotency (Infrastructure)
- [x] File logger behavior incl. dispose safety (Infrastructure)
- [x] Navigation service + shell view model state (App)
- [x] Diagnostics population and refresh command (App)
- [x] Migration sequencing, scan generations, missing-file rules (M1–M3)
- [x] Scanning resume/checkpointing and persistent job lifecycle (M3, M32)
- [x] Metadata precedence, EXIF orientation, thumbnail/video cache keys (M4, M34)
- [x] Paged gallery, timeline, search, people, places ViewModels (M5–M7, M35)
- [x] Duplicate grouping, hashing, perceptual similarity (M8–M9)
- [x] Semantic search, vision captions/tags, face grouping, OCR (M10–M19, M24)
- [x] Smart albums, Takeout ingestion, filename dates, batch selection (M22–M23, M27–M31, M37)
- [x] Backup/vacuum/export and the non-destructive organizer (M20, M25)
- [x] Packaging/performance benchmarks and texture-cache eviction (M21, M33)
- [x] Catalog data-layer performance (M38)
- [x] Append-only file-operation journal: repository, organizer wiring, ViewModel refresh (M41)
- [x] Cancellable basket-wide batches: write-phase rollback and mid-refresh interruption (M42)
- [x] Batch progress and per-photo outcomes: bulk-write skip reporting, refresh failure isolation (M43)
- [x] Journal retention: visible row count, CSV export with overwrite guard, explicit clear (M44)
- [x] Journal verification: bounded read-only destination existence/size sweep, discrepancy summary (M45)
- [x] Journal row actions: single selection, reveal with folder fallback, copy paths (M46)
- [x] Journal filtering and paging: outcome filter, 25-row pages, filter-aware totals (M47)

## Safety and concurrency regression tests (ADR 0047)

These exist specifically to keep the hardening from milestone 39 from regressing:

- `SqliteFileOrganizerServiceTests` proves a same-size/different-content destination is
  reported as a conflict, that the new copy lands under a numeric suffix, and that the
  pre-existing bytes are unchanged in both planning and execution.
- `SqliteCatalogMaintenanceServiceTests` proves backup and export reject an existing custom
  destination with an "already exists" error and never delete or truncate it, while still
  accepting new custom paths (nested parent directories are created).
- `ScanJobServiceTests.Stop_completes_when_blocked_on_a_non_pumping_ui_context` blocks on
  `StopAsync` while a `SynchronizationContext` that never pumps is current — the exact WPF
  `OnExit` shape. The test drains queued continuations on failure so a regression reports
  instead of hanging the run.
- `GalleryAiSuggestionsTests.Stale_ai_load_cannot_overwrite_a_newer_selection` holds one AI
  load with `FakeVisionSuggestionRepository.HoldNextGet`, selects another picture, then
  releases it and asserts the newer panel survives.

## Operation journal regression tests (ADR 0049)

- `SqliteFileOperationRepositoryTests` proves ids are assigned, rows round-trip, newest-first
  ordering and the limit are honored, a failed row keeps its error and null destination, and
  a real media-item link is persisted.
- `SqliteFileOrganizerServiceTests` proves a copy writes one `Copied` row, a second identical
  run writes nothing, a renamed conflict writes `ConflictCopied` with the final destination,
  a locked source writes `Failed` with the exception text while the original bytes survive,
  and an unavailable journal still lets the copy succeed.
- `OrganizeViewModelTests` proves the persisted journal loads during initialization, refreshes
  after both successful and failed runs, and a journal read failure leaves the page usable.
- `FileOperationJournalServiceTests` and `OrganizeViewModelTests` cover the retention policy
  (ADR 0052): count, CSV export with escaping and overwrite protection, and the explicit clear.

## Batch cancellation regression tests (ADR 0050)

Both tests drive the real `CancelBatchCommand` against a gated fake, so they assert ordering
rather than timing:

- `BatchOperationsTests.Cancel_during_write_leaves_every_photo_unchanged` holds the bulk write
  open with `InMemoryMediaItemRepository.BeforeSetFavoritesAsync`, verifies that the batch
  controls are disabled and Cancel is offered while running, cancels, then asserts no photo
  became a favorite, the status says "no photos were changed", and the commands return to their
  idle states.
- `BatchOperationsTests.Cancel_during_view_refresh_keeps_the_committed_write` cancels from
  `FakeGalleryQuery.BeforeFindDetailAsync` after the write committed, then asserts every rating
  is persisted, exactly one detail read happened, and the status reports that the view refresh
  was interrupted.
- `SqliteMediaItemRepositoryTests.Cancelled_batch_update_rolls_back_every_row` passes an
  already-cancelled token into `SetFavoritesAsync` and proves the single transaction leaves all
  rows untouched at the data layer.

## Batch outcome reporting regression tests (ADR 0051)

- `SqliteMediaItemRepositoryTests` asserts `SetFavoritesAsync`/`SetRatingsAsync` return every
  updated id in `ChangedIds` and put an unknown id in `SkippedIds`.
- `SqliteTagRepositoryTests` and `SqliteAlbumRepositoryTests` assert the same split for a batch
  where one item already had the tag / was already in the album.
- `BatchOperationsTests.BatchAddTag_reports_already_tagged_photos_by_name` and
  `BatchAddToAlbum_reports_photos_already_in_the_album` prove the status line separates changed
  from skipped counts and that the skipped file name appears in `BatchOutcomeText`, while the
  skipped photo still ends up tagged / in the album.
- `BatchOperationsTests.Batch_progress_tracks_the_refresh_and_clears_when_done` holds the second
  detail read, asserts "Refreshing 1 of 3" with `BatchTotal`/`BatchProcessed` at that moment, then
  asserts the progress properties reset and no outcome text remains on success.
- `BatchOperationsTests.Batch_reports_tiles_that_could_not_be_refreshed` throws from one detail
  read: every rating is still persisted, the other tiles refresh, the broken tile keeps its
  stale projection, and the status reports one tile not refreshed with its name.

## Journal retention regression tests (ADR 0052)

- `FileOperationJournalServiceTests.CountAsync_reflects_inserted_rows` proves the count shown in
  the UI comes from the table, not from the 25-row page.
- `FileOperationJournalServiceTests.ExportCsvAsync_writes_every_row_oldest_first_with_escaped_fields`
  covers the CSV contract: header, insertion order, and RFC 4180 quoting for a comma in a path,
  a quote in a file name, and a comma/quote pair in an error message.
- `FileOperationJournalServiceTests.ExportCsvAsync_never_truncates_an_existing_destination`
  writes a sentinel file and asserts it survives with an "already exists" error, while
  `ExportCsvAsync_creates_a_new_custom_destination_and_its_parent` proves a new nested path is
  created rather than refused.
- `FileOperationJournalServiceTests.ClearAsync_removes_every_row_and_reports_the_count` asserts
  the returned count, an empty repository afterwards, and 0 on a second clear.
- `OrganizeViewModelTests` proves the count loads (and falls back to the loaded rows when the
  count query fails), that export reports the written file name without dropping rows, and that
  clearing removes the rows, empties the card, and disables export again.

## Journal verification regression tests (ADR 0053, amended by ADR 0056)

- `FileOperationJournalServiceTests.VerifyAsync_classifies_existing_changed_missing_unreadable_and_not_copied_rows`
  seeds five rows (matching file, resized file, absent file, failed copy with no destination, and
  a malformed path) and asserts all five `JournalVerificationStatus` outcomes in the order the ids
  were passed, so a path the process cannot inspect is never reported as missing.
- `VerifyAsync_checks_only_the_requested_rows_and_ignores_unknown_ids` proves an empty id list
  returns `JournalVerificationResult.Empty` without querying, that an unrequested row is not
  checked, that an id no longer in the journal is skipped, and that a duplicate id counts once.
- `VerifyAsync_reports_a_file_still_at_the_recorded_size` asserts the size-match row and that the
  journal row count is unchanged afterwards — verification is read-only.
- `VerifyAsync_on_an_empty_journal_reports_nothing` covers ids that resolve to no rows.
- `OrganizeViewModelTests.VerifyJournal_populates_headline_and_caps_detail_lines` checks the
  headline counts and that the discrepancy list is capped at eight entries with an "and n more"
  tail; `VerifyJournal_reports_all_matched_when_no_discrepancies_exist` checks the explicit
  "not a byte-for-byte hash" wording when nothing differs.
- `VerifyJournal_checks_only_the_rows_currently_shown` filters to `Failed` and asserts only the
  visible failed id reaches the service, while `VerifyJournal_checks_only_the_visible_page` walks
  to a second page and asserts the 25 rows on page 1 are not re-checked.
- `VerifyJournal_is_unavailable_when_the_filter_matches_nothing` proves the command is disabled
  when the filtered page is empty, so no "checked 0 rows" banner can appear.

## Journal row-action regression tests (ADR 0054)

- `RevealSelectedOperation_shows_the_destination_of_the_selected_row` proves the commands are
  disabled without a selection, enabled with one, and pass the row's destination to the shell
  service exactly once.
- `RevealSelectedOperation_explains_a_destination_that_is_gone` covers the `FolderOpened`
  fallback wording; `RevealSelectedOperation_refuses_a_row_that_never_wrote_a_file` proves a
  failed copy with no destination never reaches the shell service.
- `CopySelectedOperationPaths_puts_both_paths_on_the_clipboard` asserts the clipboard payload
  contains both absolute paths, and `CopySelectedOperationPaths_reports_a_clipboard_held_by_another_app`
  covers the failure branch as a status message.
- `Refreshing_the_journal_drops_the_row_selection` proves a reload (for example after a clear)
  cannot leave a stale row actionable.

## Journal filtering and paging regression tests (ADR 0055)

- `SqliteFileOperationRepositoryTests.GetPage_returns_newest_first_pages_and_keeps_the_total`
  pages through five rows two at a time, checks `TotalCount` on every page, verifies an offset
  past the end and a negative offset.
- `GetPage_filters_by_outcome_and_counts_only_the_filtered_rows` proves the filtered total is
  the filter's count, not the table's, and that a failed row with no destination still roundtrips.
- `GetPage_with_a_non_positive_limit_still_reports_the_total` covers the `limit: 0` branch.
- `OrganizeViewModelTests.InitializeAsync_loads_the_newest_page_and_the_filtered_total` asserts
  the first page, its summary text and the command states; the next-page test
  (`NextJournalPage_walks_forward_and_stops_at_the_last_page`) walks to a short last page and back.
- `Outcome_filter_narrows_the_list_and_restarts_at_the_newest_page` proves filtering resets the
  index and returns only matching outcomes; `Outcome_filter_with_no_matches_explains_the_empty_list`
  checks the filtered empty message while `JournalEntryCount` still reflects the whole journal.



