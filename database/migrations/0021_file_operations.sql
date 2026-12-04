-- 0021_file_operations.sql
-- Append-only journal of organizer file operations (ADR 0049). One row per copy attempt that
-- actually touched the filesystem; identical skips and missing sources are not journaled.
-- Rows are never updated or deleted by the application, and no row ever describes a modified
-- original: the organizer only ever copies out of it.

CREATE TABLE IF NOT EXISTS file_operation (
    id               INTEGER PRIMARY KEY,
    occurred_at_utc  TEXT    NOT NULL,
    outcome          TEXT    NOT NULL CHECK (outcome IN ('Copied', 'ConflictCopied', 'Failed')),
    source_path      TEXT    NOT NULL,
    destination_path TEXT,
    file_size_bytes  INTEGER NOT NULL DEFAULT 0,
    media_item_id    INTEGER REFERENCES media_item(id) ON DELETE SET NULL,
    error            TEXT
);

-- The UI reads newest-first with a bounded limit; this index keeps that a pure index scan.
CREATE INDEX IF NOT EXISTS idx_file_operation_occurred
    ON file_operation (occurred_at_utc DESC, id DESC);
