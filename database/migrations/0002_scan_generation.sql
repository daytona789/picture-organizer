-- 0002: scan audit trail. One row per completed or failed scanner run per library.
-- Cancelled scans are deliberately not recorded: they prove nothing about absence.

CREATE TABLE scan_generation (
    id                   INTEGER PRIMARY KEY,
    library_id           INTEGER NOT NULL REFERENCES library(id),
    started_at_utc       TEXT NOT NULL,
    finished_at_utc      TEXT,
    outcome              TEXT NOT NULL CHECK (outcome IN ('Completed', 'Failed')),
    files_seen           INTEGER NOT NULL DEFAULT 0,
    files_added          INTEGER NOT NULL DEFAULT 0,
    files_updated        INTEGER NOT NULL DEFAULT 0,
    files_unchanged      INTEGER NOT NULL DEFAULT 0,
    files_marked_missing INTEGER NOT NULL DEFAULT 0,
    warning_count        INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX idx_scan_generation_library
    ON scan_generation (library_id, started_at_utc DESC);
