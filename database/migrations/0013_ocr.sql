-- 0013_ocr.sql
-- OCR extracted text cache and full-text search index (ADR 0024).
-- Text extracted by offline PP-OCR is stored in ocr_result and indexed
-- in ocr_fts for full-text search. Triggers keep ocr_fts in sync automatically.

CREATE TABLE ocr_result (
    media_item_id              INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE,
    full_text                  TEXT    NOT NULL,
    line_count                 INTEGER NOT NULL DEFAULT 0,
    word_count                 INTEGER NOT NULL DEFAULT 0,
    source_file_size_bytes     INTEGER NOT NULL,
    source_last_write_time_utc TEXT    NOT NULL,
    extracted_at_utc           TEXT    NOT NULL
);

CREATE INDEX idx_ocr_result_source ON ocr_result(source_file_size_bytes, source_last_write_time_utc);

CREATE VIRTUAL TABLE ocr_fts USING fts5(
    full_text,
    content='ocr_result',
    content_rowid='media_item_id'
);

CREATE TRIGGER ocr_fts_ai AFTER INSERT ON ocr_result BEGIN
    INSERT INTO ocr_fts(rowid, full_text) VALUES (new.media_item_id, new.full_text);
END;

CREATE TRIGGER ocr_fts_ad AFTER DELETE ON ocr_result BEGIN
    INSERT INTO ocr_fts(ocr_fts, rowid, full_text) VALUES ('delete', old.media_item_id, old.full_text);
END;

CREATE TRIGGER ocr_fts_au AFTER UPDATE OF full_text ON ocr_result BEGIN
    INSERT INTO ocr_fts(ocr_fts, rowid, full_text) VALUES ('delete', old.media_item_id, old.full_text);
    INSERT INTO ocr_fts(rowid, full_text) VALUES (new.media_item_id, new.full_text);
END;
