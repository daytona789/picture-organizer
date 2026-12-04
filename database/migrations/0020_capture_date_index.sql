-- 0020_capture_date_index.sql (ADR 0046)
-- Capture-date denormalization + paged-query indexes for the 100k-library gallery.
--
-- Problem: every gallery/search/places/organizer page sorts on media_metadata
-- .date_taken_utc, which lives in a side table. SQLite therefore temp-B-tree sorts the
-- whole filtered set on every page request. Further, the hottest predicate pair
-- (library_id, status) was only reachable through a UNIQUE(library_id, path) prefix.
--
-- Fix:
--   1. Denormalize the capture date onto media_item.capture_date_utc.
--   2. One composite index (library_id, status, capture_date_utc DESC, id DESC) makes the
--      dominant predicate/filter/sort fully index-ordered: page queries stop sorting.
--   3. Trigger-based sync keeps the denormalized column automatically consistent with
--      media_metadata.date_taken_utc for every writer (upsert, filename-date recovery).
--   4. Album members gain a (album_id, added_at_utc DESC, media_item_id DESC) ordered index.
--   5. Drop indexes provably shadowed by stronger constraints (write-cost only).

ALTER TABLE media_item ADD COLUMN capture_date_utc TEXT;

-- One-time backfill: mirror the capture date already stored in media_metadata.
UPDATE media_item
SET capture_date_utc = (
    SELECT mm.date_taken_utc
    FROM media_metadata mm
    WHERE mm.media_item_id = media_item.id
)
WHERE capture_date_utc IS NULL;

-- Keep the denormalized column in sync for every future metadata write.
CREATE TRIGGER trg_media_metadata_capture_date_after_insert
AFTER INSERT ON media_metadata
FOR EACH ROW
BEGIN
    UPDATE media_item
    SET capture_date_utc = NEW.date_taken_utc
    WHERE id = NEW.media_item_id;
END;

CREATE TRIGGER trg_media_metadata_capture_date_after_update
AFTER UPDATE OF date_taken_utc ON media_metadata
FOR EACH ROW
BEGIN
    UPDATE media_item
    SET capture_date_utc = NEW.date_taken_utc
    WHERE id = NEW.media_item_id;
END;

-- The gallery pager: WHERE library_id = ? AND status = 'Present' ORDER BY capture DESC, id DESC.
CREATE INDEX idx_media_item_library_status_date
ON media_item (library_id, status, capture_date_utc DESC, id DESC);

-- The album member pager: WHERE album_id = ? ORDER BY added_at_utc DESC, media_item_id DESC.
CREATE INDEX idx_album_item_album_added
ON album_item (album_id, added_at_utc DESC, media_item_id DESC);

-- Shadowed by UNIQUE(album_id, media_item_id) (migration 0006): prefix unreachable value.
DROP INDEX IF EXISTS idx_album_item_album;

-- Shadowed by the PRIMARY KEY (person_id, face_id) (migration 0012).
DROP INDEX IF EXISTS idx_person_face_person;

-- Shadowed by the UNIQUE(library_id, normalized_path) prefix (migration 0001).
DROP INDEX IF EXISTS idx_media_item_library_id;
