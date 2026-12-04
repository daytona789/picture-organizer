-- 0004_media_assets.sql
-- Extracted metadata and generated thumbnails for cataloged media items.
-- Conventions unchanged: UTC ISO-8601 "O" timestamps, COLLATE NOCASE identity paths.
-- Staleness model: a metadata/thumbnail row is current only while the recorded source
-- size and last-write time still match the media_item row (ADR 0009).

CREATE TABLE media_metadata (
    media_item_id            INTEGER PRIMARY KEY REFERENCES media_item(id),
    source_file_size_bytes   INTEGER NOT NULL,
    source_last_write_time_utc TEXT  NOT NULL,
    camera_make              TEXT,
    camera_model             TEXT,
    date_taken_utc           TEXT,
    width_px                 INTEGER,
    height_px                INTEGER,
    orientation              INTEGER NOT NULL DEFAULT 1 CHECK (orientation BETWEEN 1 AND 8),
    gps_latitude             REAL,
    gps_longitude            REAL
);

-- One row per (media item, variant). Thumbnails are regenerable cache artifacts.
CREATE TABLE thumbnail (
    media_item_id            INTEGER NOT NULL REFERENCES media_item(id),
    variant                  TEXT    NOT NULL CHECK (variant IN ('Grid', 'Preview')),
    relative_path            TEXT    NOT NULL UNIQUE,
    format                   TEXT    NOT NULL CHECK (format IN ('JPEG')),
    width_px                 INTEGER NOT NULL,
    height_px                INTEGER NOT NULL,
    source_file_size_bytes   INTEGER NOT NULL,
    source_last_write_time_utc TEXT  NOT NULL,
    generated_at_utc         TEXT    NOT NULL,
    PRIMARY KEY (media_item_id, variant)
);
