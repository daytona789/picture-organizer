-- 0016_vision_job_kind.sql
-- Widens background_job.kind to include 'Vision' by rebuilding the table.
-- SQLite cannot alter a CHECK constraint; the documented procedure is
-- CREATE new -> INSERT SELECT -> DROP old -> RENAME (ADR 0009, ADR 0025, ADR 0030).

CREATE TABLE background_job_new (
    id                 INTEGER PRIMARY KEY,
    library_id         INTEGER REFERENCES library(id),
    kind               TEXT    NOT NULL CHECK (kind IN ('Scan', 'Thumbnails', 'Ocr', 'Vision')),
    status             TEXT    NOT NULL DEFAULT 'Queued'
                               CHECK (status IN ('Queued', 'Running', 'Completed', 'Failed', 'Cancelled')),
    queued_at_utc      TEXT    NOT NULL,
    started_at_utc     TEXT,
    finished_at_utc    TEXT,
    files_processed    INTEGER NOT NULL DEFAULT 0,
    files_total        INTEGER NOT NULL DEFAULT 0,
    scan_generation_id INTEGER REFERENCES scan_generation(id),
    last_error         TEXT
);

INSERT INTO background_job_new SELECT * FROM background_job;

DROP TABLE background_job;

ALTER TABLE background_job_new RENAME TO background_job;

CREATE INDEX idx_background_job_status_queued ON background_job (status, queued_at_utc);
