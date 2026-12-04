-- 0018_video_duration.sql
-- Adds duration_seconds to media_metadata for video playback duration indexing.

ALTER TABLE media_metadata ADD COLUMN duration_seconds REAL;
