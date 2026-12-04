# ADR 0011: Timeline, favorites, ratings, tags, albums

## Context
Milestone 6 adds the first user-authored organization: chronological browsing plus
favorites, star ratings, tags, and logical albums. Product rules apply unchanged:
everything is catalog metadata; files are never copied, moved, renamed, or deleted.

## Decision

### Schema (migration 0006)
- `media_item` gains two columns via `ALTER TABLE`:
  - `favorite INTEGER NOT NULL DEFAULT 0`
  - `rating INTEGER NULL CHECK (rating IS NULL OR rating BETWEEN 1 AND 5)`
- Tags and albums are separate many-to-many structures:
  - `tag(id, name NOCASE UNIQUE, created_at_utc)` joined through
    `media_tag(media_item_id, tag_id)` with composite PK.
  - `album(id, name NOCASE UNIQUE, created_at_utc)` joined through
    `album_item(album_id, media_item_id, added_at_utc)` with UNIQUE per pair.
- All FKs cascade on delete: deleting a tag or an album removes only join rows.
  Deleting anything can never touch a file.
- Scan reconciliation (`RecordObservation`) updates size/mtime/status only — user
  organization survives rescans by construction.

### Query layer (`IGalleryQuery`)
- Album contents reuse the gallery projection: `QueryAlbumPageAsync` joins
  `album_item` → `media_item` (+ metadata/Grid thumb), filters Present images,
  orders newest-membership-first with id-descending tiebreak.
- Gallery entries now carry `IsFavorite`/`Rating` so tiles and details stay in sync
  with one read.

### UI
- **Gallery details panel**: favorite toggle, rating display + picker, tag chips with
  create-if-missing input, "add to album" picker. Every mutation persists immediately
  then refreshes that item's tile and details from the query layer.
- **Timeline**: pages of gallery entries grouped into contiguous capture-month sections
  ("March 2024"; undated last). Rendered as ONE flat virtualized list of header/tile
  rows so WPF's stock VirtualizingStackPanel keeps working even when a single month has
  thousands of photos — chunks never span a section boundary.
- **Albums page**: create/delete albums, browse members as paged tiles, remove members.
  Removing or deleting never touches files; status messages state this.

### Fakes discipline (testing)
In-memory fakes that model overlapping views of the same row raise change events
(`ItemMutated`, `ItemRemoved`) so cooperating fakes observe mutations exactly like
distinct queries against one database would in production.

## Consequences
- Favorites/ratings are single-valued per photo; history is not tracked (no undo yet).
- Tag names are unique case-insensitively; renaming tags is deferred until needed.
- Albums are flat (no nesting) and unordered beyond membership recency.

## Revisit conditions
- If users want smart albums (saved queries), add a query-backed album kind later.
- If timeline grouping proves coarse for huge spans, add year-level collapse rows.
