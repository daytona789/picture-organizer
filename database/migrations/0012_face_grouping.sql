-- 0012_face_grouping.sql
-- Face detections, embeddings, and person clusters (ADR 0021).
-- Bounding boxes and embeddings are derived cache data referencing media_item(id) ON DELETE CASCADE.
-- A person represents a recognized identity/cluster with user-assigned or generated names.

CREATE TABLE detected_face (
    id                         INTEGER PRIMARY KEY,
    media_item_id              INTEGER NOT NULL REFERENCES media_item(id) ON DELETE CASCADE,
    x                          INTEGER NOT NULL,
    y                          INTEGER NOT NULL,
    width                      INTEGER NOT NULL,
    height                     INTEGER NOT NULL,
    detection_score            REAL    NOT NULL,
    source_file_size_bytes     INTEGER NOT NULL,
    source_last_write_time_utc TEXT    NOT NULL,
    detected_at_utc            TEXT    NOT NULL
);

CREATE INDEX idx_detected_face_media ON detected_face(media_item_id);

CREATE TABLE face_embedding (
    face_id                    INTEGER PRIMARY KEY REFERENCES detected_face(id) ON DELETE CASCADE,
    algo_version               TEXT    NOT NULL,
    vector                     BLOB    NOT NULL,
    embedded_at_utc            TEXT    NOT NULL,
    CHECK (length(vector) > 0)
);

CREATE INDEX idx_face_embedding_algo ON face_embedding(algo_version);

CREATE TABLE person (
    id                         INTEGER PRIMARY KEY,
    name                       TEXT    NOT NULL COLLATE NOCASE UNIQUE,
    created_at_utc             TEXT    NOT NULL
);

CREATE TABLE person_face (
    person_id                  INTEGER NOT NULL REFERENCES person(id) ON DELETE CASCADE,
    face_id                    INTEGER NOT NULL UNIQUE REFERENCES detected_face(id) ON DELETE CASCADE,
    assigned_at_utc            TEXT    NOT NULL,
    PRIMARY KEY (person_id, face_id)
);

CREATE INDEX idx_person_face_person ON person_face(person_id);
