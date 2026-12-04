-- Milestone 6: favorites, ratings, tags, albums (ADR 0011).
-- Favorites/ratings live on media_item; tags and albums are separate tables joined
-- many-to-many. All references cascade so removing a tag or album never touches files.

ALTER TABLE media_item ADD COLUMN favorite INTEGER NOT NULL DEFAULT 0;
ALTER TABLE media_item ADD COLUMN rating INTEGER CHECK (rating IS NULL OR rating BETWEEN 1 AND 5);

CREATE TABLE tag (
    id             INTEGER PRIMARY KEY,
    name           TEXT NOT NULL COLLATE NOCASE UNIQUE,
    created_at_utc TEXT NOT NULL
);

CREATE TABLE media_tag (
    media_item_id INTEGER NOT NULL REFERENCES media_item(id) ON DELETE CASCADE,
    tag_id        INTEGER NOT NULL REFERENCES tag(id) ON DELETE CASCADE,
    PRIMARY KEY (media_item_id, tag_id)
);

CREATE INDEX idx_media_tag_tag ON media_tag(tag_id);

CREATE TABLE album (
    id             INTEGER PRIMARY KEY,
    name           TEXT NOT NULL COLLATE NOCASE UNIQUE,
    created_at_utc TEXT NOT NULL
);

CREATE TABLE album_item (
    id            INTEGER PRIMARY KEY,
    album_id      INTEGER NOT NULL REFERENCES album(id) ON DELETE CASCADE,
    media_item_id INTEGER NOT NULL REFERENCES media_item(id) ON DELETE CASCADE,
    added_at_utc  TEXT NOT NULL,
    UNIQUE (album_id, media_item_id)
);

CREATE INDEX idx_album_item_album ON album_item(album_id);
