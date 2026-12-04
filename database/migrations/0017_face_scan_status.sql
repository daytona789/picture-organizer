-- 0017_face_scan_status.sql
-- Records face scan completion per media item so photos with zero faces are not re-analyzed repeatedly.

CREATE TABLE media_face_scan (
    media_item_id              INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE,
    algo_version               TEXT    NOT NULL,
    faces_detected_count       INTEGER NOT NULL DEFAULT 0,
    source_file_size_bytes     INTEGER NOT NULL,
    source_last_write_time_utc TEXT    NOT NULL,
    scanned_at_utc             TEXT    NOT NULL
);

CREATE INDEX idx_media_face_scan_algo ON media_face_scan(algo_version);

-- Seed existing detected faces into media_face_scan so previously scanned photos with faces are remembered.
INSERT OR IGNORE INTO media_face_scan (
    media_item_id,
    algo_version,
    faces_detected_count,
    source_file_size_bytes,
    source_last_write_time_utc,
    scanned_at_utc
)
SELECT df.media_item_id,
       COALESCE(fe.algo_version, 'yunet-sface-v1'),
       COUNT(df.id),
       df.source_file_size_bytes,
       df.source_last_write_time_utc,
       MAX(df.detected_at_utc)
FROM detected_face df
LEFT JOIN face_embedding fe ON fe.face_id = df.id
GROUP BY df.media_item_id, df.source_file_size_bytes, df.source_last_write_time_utc;
