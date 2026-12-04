# Security and privacy

The application is offline-first. There is no telemetry, no remote logging, no analytics,
and no cloud service of any kind.

## Data-safety rules (mandatory)

1. Original photographs remain in their existing folders.
2. The catalog is an index, not an owner; scanning is read-only.
3. Never rotate, rewrite metadata, rename, move, or delete an original during scanning.
4. Cache, database, and recognition-index deletion never affect originals.
5. Duplicate detection and similarity never delete automatically.
6. Missing ≠ deleted; one failed scan is not proof of deletion.
7. No permanent-delete feature in early releases.
8. File mutation requires preview + user confirmation + operation journal. The organizer's only
   mutation is copying into a user-chosen destination after a dry-run preview; every actual
   copy attempt is appended to `file_operation`. That table has no update path and is never
   pruned automatically; the only deletion is a full, user-confirmed clear that removes every
   row at once (ADR 0052). It never stores image bytes (ADR 0049).
9. Copies made by the organizer never overwrite an existing file: equal length alone is
   not identity, so a destination is skipped only after a byte-for-byte comparison
   (ADR 0047).
10. Backup and metadata export never delete or truncate an existing file; they create new
    files only and report a conflict otherwise (ADR 0047).
11. Journal exports are user-initiated. The CSV contains absolute source/destination paths and
    error text, is written only to the local exports directory or a user-chosen path, and is
    never uploaded or logged (ADR 0052).
12. Journal verification is read-only: it stats recorded destinations and never copies, moves,
    renames, repairs, or deletes anything. It covers the rows currently listed, so the summary
    always matches the visible filter and page (ADR 0056). A size match confirms presence and
    length only, not byte-for-byte identity, and a path that cannot be inspected is reported as
    unreadable rather than missing (ADR 0053).
13. Revealing or copying a journal row is user-initiated and read-only. "Reveal" only opens
    Explorer (degrading to the containing folder when the file is gone) and never "restores" or
    re-copies a file; "Copy paths" only writes text to the local clipboard and logs nothing
    (ADR 0054).

## Logging rules

Structured local logs only (currently `logs/app-*.log`). Never log: image or thumbnail bytes,
embeddings, face data, full OCR content by default, names assigned to face groups, tokens,
secrets, API keys. Logs may contain timestamps, severity, operation, stable error codes,
media IDs, sanitized paths, and exception details.

## Local AI security boundaries

- LM Studio integration (future) uses loopback `http://127.0.0.1:1234` only by default;
  non-loopback endpoints are rejected unless an explicit advanced setting allows them.
- Optional bearer-token support; tokens stored via Windows-protected storage; never logged.
- No MCP/tool execution exposed from the organizer; no LAN serving enabled by the app.
- Images sent for analysis are metadata-stripped previews (EXIF/GPS/XMP removed).
- All inference stays on-device; nothing leaves localhost.

## Hardware identifiers

Do not store device IDs, product IDs, serial numbers, or other machine identifiers.
