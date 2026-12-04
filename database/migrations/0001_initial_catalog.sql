-- 0001_initial_catalog.sql
-- Initial catalog schema: library roots and media items.
-- Conventions:
--   * Timestamps are UTC ISO-8601 "O" strings (sortable, round-trippable).
--   * Identity paths use COLLATE NOCASE to mirror NTFS default case-insensitivity.
--   * media_item.status is 'Present' or 'Missing'; Missing is observational only.

CREATE TABLE library (
    id                   INTEGER PRIMARY KEY,
    name                 TEXT    NOT NULL,
    root_path            TEXT    NOT NULL,
    normalized_root_path TEXT    NOT NULL COLLATE NOCASE UNIQUE,
    created_at_utc       TEXT    NOT NULL
);

CREATE TABLE media_item (
    id                  INTEGER PRIMARY KEY,
    library_id          INTEGER NOT NULL REFERENCES library(id),
    normalized_path     TEXT    NOT NULL COLLATE NOCASE,
    display_path        TEXT    NOT NULL,
    directory_path      TEXT    NOT NULL,
    file_name           TEXT    NOT NULL,
    extension           TEXT    NOT NULL,
    file_size_bytes     INTEGER NOT NULL,
    last_write_time_utc TEXT    NOT NULL,
    date_added_utc      TEXT    NOT NULL,
    status              TEXT    NOT NULL DEFAULT 'Present'
                                CHECK (status IN ('Present', 'Missing')),
    UNIQUE (library_id, normalized_path)
);

CREATE INDEX idx_media_item_library_id ON media_item (library_id);
CREATE INDEX idx_media_item_status ON media_item (status);
CREATE INDEX idx_media_item_file_name ON media_item (file_name);
