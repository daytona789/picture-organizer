-- 0015_smart_albums.sql
-- Milestone 23: Smart & Dynamic Saved Albums (ADR 0029).
-- Albums gain is_smart flag and criteria_json for live evaluated rules.
-- Backwards compatible with existing static albums (is_smart = 0, criteria_json = NULL).

ALTER TABLE album ADD COLUMN is_smart INTEGER NOT NULL DEFAULT 0;
ALTER TABLE album ADD COLUMN criteria_json TEXT NULL;
