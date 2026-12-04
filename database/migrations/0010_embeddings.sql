-- 0010_embeddings.sql
-- CLIP image embeddings powering natural-language (semantic) search (ADR 0017).
-- Same staleness model as content_hash / perceptual_hash: a row is current only
-- while algo_version matches AND the recorded source size and last-write time still
-- match the LIVE file at indexing time. Vectors are little-endian float32 BLOBs;
-- dimensionality follows from algo_version (512 for clip-vit-b32-512-v1).

CREATE TABLE image_embedding (
    media_item_id            INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE,
    algo_version             TEXT    NOT NULL,
    vector                   BLOB    NOT NULL,
    source_file_size_bytes   INTEGER NOT NULL,
    source_last_write_time_utc TEXT  NOT NULL,
    indexed_at_utc           TEXT    NOT NULL,
    CHECK (length(vector) > 0)
);

-- Index sweeps validate versions across the whole library at once.
CREATE INDEX idx_image_embedding_algo ON image_embedding(algo_version);
