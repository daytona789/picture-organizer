-- 0009_perceptual_hash.sql
-- Versioned perceptual-hash cache for visual-similarity review (ADR 0014).
-- Same conventions and staleness model as content_hash / media_metadata /
-- thumbnail: a row is current only while algo_version matches AND the recorded
-- source size and last-write time still match the LIVE file at scan time.

CREATE TABLE perceptual_hash (
    media_item_id            INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE,
    algo_version             TEXT    NOT NULL,
    hash_hex                 TEXT    NOT NULL,
    file_size_bytes          INTEGER NOT NULL,
    last_write_time_utc      TEXT    NOT NULL,
    hashed_at_utc            TEXT    NOT NULL
);

-- Clustering loads all rows for a library; the algorithm index supports cheap
-- invalidation sweeps when the hash definition changes.
CREATE INDEX idx_perceptual_hash_algo ON perceptual_hash(algo_version);
