# 0053. Read-Only Operation-Journal Verification

- **Status:** Accepted
- **Date:** 2026-11-13
- **Milestone:** 45

## Context

`file_operation` records every copy attempted by the organizer (ADR 0049), and ADR 0052 added
visibility into row growth, CSV export, and explicit confirmed clearing. Once a run finishes,
users still had no way inside the app to re-check whether the copied destination files recorded
in the journal still exist on disk and at what size — for example before deciding whether a
destination drive is intact or before clearing old journal entries.

Two constraints govern how this check may work:

- **Original photographs and copied files are sacred (Durable rule 2):** Verification must be
  strictly read-only. Nothing is copied, moved, renamed, repaired, or deleted.
- **Honest reporting (ADR 0047):** Checking file existence and byte length (`FileInfo.Length`)
  is fast and non-invasive, but equal length does not prove byte-for-byte identity. And a path
  that cannot be inspected (locked, permission-denied, or malformed) must never be reported as
  "missing".

## Decision

1. **Bounded, newest-first read-only sweep (amended by ADR 0056):**
   `IFileOperationJournalService.VerifyRecentAsync(int limit = 200)`
   reads the newest `limit` rows from `file_operation` (`ORDER BY id DESC LIMIT $limit`) and
   inspects each recorded `destination_path` by resolving it with `Path.GetFullPath`, calling
   `File.GetAttributes` to separate "absent" from "inaccessible", and comparing `FileInfo.Length`
   with the recorded `file_size_bytes`. `FileInfo.Exists` is deliberately avoided: it swallows
   malformed-path and access-denied exceptions and returns `false`, which would misreport an
   unreadable path as missing. ADR 0056 replaced the fixed newest-200 window with
   `VerifyAsync(IReadOnlyList<long> operationIds)` so the sweep follows the visible page; the
   inspection rules below are unchanged.

2. **Five explicit outcomes (`JournalVerificationStatus`):**
   - `SizeMatches`: the destination file exists and its current byte length equals `file_size_bytes`.
   - `SizeDiffers`: the destination file exists, but its current byte length differs from `file_size_bytes`.
   - `Missing`: nothing exists at the recorded destination path (or a directory occupies it, so
     the copied file itself is gone).
   - `Unreadable`: inspecting the path threw `IOException`, `UnauthorizedAccessException`,
     `ArgumentException`, `NotSupportedException`, or `SecurityException`; absence is never claimed.
   - `NotCopied`: the journal row had no destination path (for example, a failed copy).

3. **Explicitly non-cryptographic:** The UI and documentation state that a size match confirms
   presence and file length only, not a byte-for-byte hash match.

4. **Organize page integration (amended by ADR 0056):** `OrganizeViewModel` exposes
   `VerifyJournalCommand` (enabled whenever the visible page has rows and no organize/preview run is
   active) and displays the headline counts plus up to `VerificationDetailLimit` (8) discrepancy
   rows inside the Operation Journal card. Any journal reload (`RefreshJournalAsync`) invalidates
   and clears the previous verification banner so stale results are never shown.

## Consequences

- **Positive:** Users can verify recent organizer output on demand with zero disk mutations and
  zero new dependencies. Errors and unreadable paths are surfaced honestly without falsely
  declaring files missing.
- **Negative / Trade-offs:** Verification was bounded to the newest 200 rows in the original
  milestone to keep the UI check responsive; ADR 0056 later made it bounded by the visible page
  instead. It checks file length rather than computing SHA-256 over destination files.
- **Explicitly out of scope:** Automatic/scheduled verification, deleting or "undoing" copied
  files, and full-catalog SHA-256 re-hashing during journal verification.
