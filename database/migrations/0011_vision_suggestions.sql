-- 0011_vision_suggestions.sql
-- Advisory AI output from the optional local vision assistant (ADR 0019).
-- Suggestions are NEVER the approved catalog: tags become real tags only when a
-- human accepts them (which creates/assigns via tag + media_tag), captions are
-- display-only facts. Status lifecycle: Pending -> Accepted | Rejected (| Edited,
-- reserved for accept-with-modification in a future milestone).

CREATE TABLE vision_suggestion (
    id             INTEGER PRIMARY KEY,
    media_item_id  INTEGER NOT NULL REFERENCES media_item(id) ON DELETE CASCADE,
    kind           TEXT    NOT NULL CHECK (kind IN ('Caption', 'Tag')),
    content        TEXT    NOT NULL,
    status         TEXT    NOT NULL CHECK (status IN ('Pending', 'Accepted', 'Rejected', 'Edited')),
    model_id       TEXT    NOT NULL,
    created_at_utc TEXT    NOT NULL,
    decided_at_utc TEXT
);

-- Details-panel loads are per picture.
CREATE INDEX idx_vision_suggestion_media ON vision_suggestion(media_item_id);

-- At most one open caption per picture; re-describing replaces pendings instead.
CREATE UNIQUE INDEX uq_vision_suggestion_pending_caption
    ON vision_suggestion(media_item_id) WHERE kind = 'Caption' AND status = 'Pending';

-- One pending row per suggested tag string per picture (case-insensitive, matching
-- tag-name semantics); repeated suggestions collapse; decided rows stay free to repeat.
CREATE UNIQUE INDEX uq_vision_suggestion_pending_tag
    ON vision_suggestion(media_item_id, content COLLATE NOCASE) WHERE kind = 'Tag' AND status = 'Pending';
