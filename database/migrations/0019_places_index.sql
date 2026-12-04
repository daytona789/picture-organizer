-- 0019_places_index.sql
-- Offline-indexed geographical locations (city, country, region) for geotagged media items.
-- Populated purely offline from extracted EXIF GPS coordinates via offline reverse geocoding.

CREATE TABLE IF NOT EXISTS media_place (
    media_item_id            INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE,
    country_code             TEXT    NOT NULL,
    country_name             TEXT    NOT NULL,
    admin_region             TEXT,
    city_name                TEXT    NOT NULL,
    latitude                 REAL    NOT NULL,
    longitude                REAL    NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_media_place_country ON media_place(country_name);
CREATE INDEX IF NOT EXISTS idx_media_place_city ON media_place(country_name, city_name);
