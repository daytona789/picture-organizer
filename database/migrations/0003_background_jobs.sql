-- 0003: persistent background jobs (M3). Single-process queue; SQLite is the source of truth
-- so queued work survives restarts and interrupted runs can be detected at recovery.

CREATE TABLE background_job (
    id                 INTEGER PRIMARY KEY,
    library_id         INTEGER REFERENCES library(id),
    kind               TEXT NOT NULL CHECK (kind IN ('Scan')),
    status             TEXT NOT NULL CHECK (status IN ('Queued', 'Running', 'Completed', 'Failed', 'Cancelled')),
    queued_at_utc      TEXT NOT NULL,
    started_at_utc     TEXT,
    finished_at_utc    TEXT,
    files_processed    INTEGER NOT NULL DEFAULT 0,
    files_total        INTEGER NOT NULL DEFAULT 0,
    scan_generation_id INTEGER REFERENCES scan_generation(id),
    last_error         TEXT
);

CREATE INDEX idx_background_job_status ON background_job (status, queued_at_utc);
