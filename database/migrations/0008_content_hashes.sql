-- Milestone 8: exact duplicate detection (ADR 0013).
-- SHA-256 hashes cached per media item with size+mtime staleness stamps, mirroring the
-- media_metadata/thumbnail model. The size index makes candidate grouping cheap.

CREATE TABLE content_hash (
    media_item_id        INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE,
    file_size_bytes      INTEGER NOT NULL,
    last_write_time_utc  TEXT NOT NULL,
    sha256_hex           TEXT NOT NULL,
    hashed_at_utc        TEXT NOT NULL
);

CREATE INDEX idx_content_hash_sha ON content_hash(sha256_hex);

CREATE INDEX idx_media_item_size ON media_item(file_size_bytes);
