-- Milestone 7: FTS5 full-text search (ADR 0012).
-- External-content FTS5 index over media_item file/folder names. Kept in sync by
-- triggers so repositories stay plain SQL; a one-shot rebuild backfills existing rows.

CREATE VIRTUAL TABLE media_fts USING fts5(
    file_name,
    directory_path,
    content='media_item',
    content_rowid='id'
);

CREATE TRIGGER media_fts_ai AFTER INSERT ON media_item BEGIN
    INSERT INTO media_fts(rowid, file_name, directory_path)
    VALUES (new.id, new.file_name, new.directory_path);
END;

CREATE TRIGGER media_fts_ad AFTER DELETE ON media_item BEGIN
    INSERT INTO media_fts(media_fts, rowid, file_name, directory_path)
    VALUES ('delete', old.id, old.file_name, old.directory_path);
END;

CREATE TRIGGER media_fts_au AFTER UPDATE OF file_name, directory_path ON media_item BEGIN
    INSERT INTO media_fts(media_fts, rowid, file_name, directory_path)
    VALUES ('delete', old.id, old.file_name, old.directory_path);
    INSERT INTO media_fts(rowid, file_name, directory_path)
    VALUES (new.id, new.file_name, new.directory_path);
END;

INSERT INTO media_fts(media_fts) VALUES ('rebuild');
