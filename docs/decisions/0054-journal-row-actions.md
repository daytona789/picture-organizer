# 0054. Journal Row Actions: Reveal and Copy, Never Repair

- **Status:** Accepted
- **Date:** 2026-11-26
- **Milestone:** 46

## Context

The Organize page lists the newest 25 journal entries and, at the time, could verify the newest 200
on disk (ADR 0053; later changed to the rows in view by ADR 0056) — but a user who saw an
interesting row — or a `Missing` finding — had no way to act on
it from inside the app. The two things a user actually wants at that moment are "show me where
that file is" and "give me the paths so I can use them elsewhere". Both are read-only.

Three constraints apply:

- **Original photographs and copied files are sacred (Durable rule 2).** Acting on a row must not
  create, repair, rename, or delete anything — least of all "restore" a missing file.
- **ViewModels never touch processes, directories, or UI globals.** The existing page already
  broke this slightly for `OpenDestination`, and the video player calls `explorer.exe` directly.
  Adding two more such calls in a ViewModel would make them untestable and spread the rule-breaking.
- **The clipboard is a shared, failure-prone OS resource.** It can be locked by another process,
  and a failed copy must be a status message, not an exception.

## Decision

1. **Two row actions, driven by a single selection.** The journal grid selects one row
   (`SelectedOperation`); `Reveal in Explorer` and `Copy paths` are enabled only when a row is
   selected and are cleared whenever the journal reloads, so a stale row can never be acted on.

2. **Reveal degrades honestly.** `IShellService.RevealFile` selects the file when it still exists,
   otherwise opens its containing folder, otherwise reports that nothing could be opened. The
   three outcomes are explicit (`FileSelected`, `FolderOpened`, `NotPossible`) so the status line
   can say which one happened instead of pretending the file was found.

3. **Copy is local and explicit.** `Copy paths` places `Source`, `Destination`, local time, and
   outcome on the clipboard. A missing destination is shown as `(none: the copy never completed)`
   rather than an empty string. Nothing copied is logged.

4. **Windows integration lives behind App services.** `IShellService` / `WpfShellService` and
   `IClipboardService` / `ClipboardService` sit in `PictureOrganizer.App/Services` beside
   `IFolderPickerService`. ViewModels depend on the interfaces, tests use fakes, and all
   `Process.Start`, `File.Exists`, and `Clipboard.SetText` calls stay in one place per concern.

## Consequences

- **Positive:** A verification finding can be acted on immediately, and paths can be reused
  without retyping them. The ViewModel gained no new platform dependency, so the row actions are
  covered by fast unit tests. A busy clipboard is a status message rather than a crash.
- **Negative / Trade-offs:** The journal card gained a second toolbar row and a selection concept
  that ADR 0049's read-only list did not have. `SelectedOperation` is cleared on every refresh,
  so a user verifying twice must re-select a row.
- **Explicitly out of scope:** opening the source *photo* (which would launch the default image
  viewer and is a different, privacy-relevant action), "restore"/re-copy of a missing destination,
  and any per-row deletion of journal entries.

## Related

- ADR 0049 (append-only journal), ADR 0052 (retention), ADR 0053 (read-only verification).
