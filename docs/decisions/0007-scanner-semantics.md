# ADR 0007: Scanner semantics

## Context
M2 introduces the recursive scanner that populates the catalog from library roots. The
product's hard rules — originals are sacred, "missing" ≠ deleted, no auto-delete — must be
enforced by construction, and repeated scans of an unchanged tree must be cheap and identical.

## Decision
`FileSystemLibraryScanner` follows these rules:

1. **Read-only.** User files are touched for metadata only (`FileInfo.Length`,
   `LastWriteTimeUtc`). The scanner never writes, renames, moves, or deletes anything inside a
   library.
2. **Index everything.** All regular files are cataloged regardless of extension; format
   classification arrives with metadata extraction (M4). Filtering earlier would require
   backfills whenever supported formats expand.
3. **Never follow reparse points.** Junctions/symlinks (files or directories) are skipped:
   they can loop and can escape the library root.
4. **Determinism.** Files are processed in case-insensitive sorted full-path order;
   `date_added_utc` is the shared scan-start timestamp; progress is reported every 128 files.
5. **Change detection** uses size + last-write-time (UTC). Unchanged rows are not written.
6. **Absence requires proof.** Reconciliation (marking `Missing`) runs only when *every*
   directory was enumerable. Any directory-access warning skips reconciliation entirely for
   that run — one failed scan proves nothing. File-metadata warnings do not block it because
   enumeration already proved existence.
7. **Audit trail.** Every completed or failed run inserts a `scan_generation` row with exact
   counts. Cancelled runs insert nothing: they prove nothing either way.

## Alternatives considered
FileSystemWatcher-based live indexing (deferred; polling scanner first, watcher later behind
the same interface); ACL-based test simulation (rejected as unreliable unprivileged); hashing
content on every scan (an M8 concern, too slow for M2).

## Consequences
Scans are predictable, repeatable, and safe by construction. Per-row reconciliation updates
are acceptable at M2 volumes; M3's persistent-job work may batch them. Hidden/system attributes
are indexed like any other file for now; exclusion rules belong to a later milestone if real
libraries demand them.

## Revisit conditions
If users report junction-heavy trees or huge unchanged libraries making scans slow, revisit
(3) as a documented option and batch reconciliation updates.
