# ADR 0029: Smart and Dynamic Saved Albums (Rules-Based Albums)

Date: 2026-09-14
Status: Accepted
Milestone: 23

## Context

Users organize photos through standard albums, but manual photo curation across large catalogs requires tedious photo-by-photo addition. Users frequently need dynamic collections that automatically stay up-to-date as new photos are imported, rated, or tagged (e.g., "5-Star Favorites", "Photos Tagged 'Trip'", "Photos with Person Alice", or search filter queries).

To adhere to Picture Organizer's durable architecture and privacy rules:
1. **Sacred Originals**: Original files must never be moved, renamed, copied, or modified.
2. **Deterministic & Offline**: Rules are evaluated dynamically at query time using local SQLite queries.
3. **Consistency & Safety**: Smart albums define saved rules; photos match dynamically rather than through static join rows in `album_item`. Manual item add/remove on smart albums is prevented.
4. **Zero Telemetry / Zero Cloud**: Fully offline execution.

## Decisions

### 1. Database Schema Extension (`0015_smart_albums.sql`)
The `album` table is extended with two columns:
- `is_smart INTEGER NOT NULL DEFAULT 0`
- `criteria_json TEXT NULL`
Existing albums default to `is_smart = 0` (static manual collections using `album_item`), maintaining 100% backward compatibility.

### 2. Domain Representation (`SmartAlbumCriteria`)
Defined `SmartAlbumCriteria` in `PictureOrganizer.Core.Entities`:
- `FavoritesOnly`: bool
- `MinRating`: int? (1 to 5 stars)
- `TagId` / `TagName`: long? / string?
- `PersonId` / `PersonName`: long? / string?
- `TextQuery`: string? (matched via FTS against file/folder name or OCR text)
- `FromDateUtc` / `ToDateUtc`: DateTimeOffset?
- `LibraryId`: long?
- `ToSummaryText()`: formats human-readable rule summary (e.g. `Favorites • Rating 4★+ • Tag: Vacation`).

### 3. Dynamic Query Layer (`SqliteGalleryQuery` & `SqliteAlbumRepository`)
- In `SqliteGalleryQuery.QueryAlbumPageAsync` and `CountAlbumAsync`:
  - Inspects `album.is_smart`.
  - When `is_smart = 1`, parses `criteria_json` and executes a dynamic filter query over `media_item`, joining `media_metadata`, `media_tag`, `person_face`, and FTS virtual tables as required.
  - Results are paged and ordered deterministically (`date_taken_utc DESC, m.id DESC`).
- In `SqliteAlbumRepository.GetAllSummariesAsync`:
  - For smart albums, live item counts are evaluated dynamically using indexed count queries.
- `AddItemAsync` and `RemoveItemAsync` check `is_smart` and throw `InvalidOperationException` if called on a smart album.

### 4. User Experience & Search Integration
- **Albums Page**:
  - Albums list displays `⚡` badge for smart albums.
  - Added an inline smart album creation panel allowing users to define name, minimum rating, favorites-only, tag filter, person filter, and text keywords.
  - Selecting a smart album displays its live matching photo count, rule summary in the status message, and safely hides the manual "Remove from album" button in favor of an informational note.
- **Search Page**:
  - Added a **⚡ Save as smart album** button next to the Search button.
  - Clicking this saves the user's active search filters as a persistent, live-updating smart album with 1 click.

## Consequences

- Users can create dynamic, self-updating smart albums from either the Albums page or the Search page.
- Zero new dependencies added.
- Original files remain strictly untouched.
