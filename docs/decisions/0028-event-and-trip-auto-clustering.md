# ADR 0028: Event and Trip Auto-Clustering (Auto-Suggested Albums)

Date: 2026-09-14
Status: Accepted
Milestone: 22

## Context

Users with large photo libraries frequently have unorganized pictures spanning vacations, weekend trips, and family gatherings. Creating albums manually photo-by-photo is tedious. Users requested automatic organization and album suggestions based on their existing photographs.

To preserve Picture Organizer's core principles:
1. **Sacred Originals**: Original files must never be touched, moved, renamed, or modified.
2. **Deterministic & Offline**: Event clustering must run locally and deterministically using photo timestamps without external network requests.
3. **User Control**: Suggestions must never be automatically forced into the database; users review suggested events and can create albums with 1 click or dismiss them.
4. **Performance**: Scanning and clustering should execute efficiently over thousands of photos without loading full-resolution images into memory.

## Decisions

### 1. Chronological Gap-Based Clustering (`DateTimeEventClusterer`)
Photos are clustered based on temporal proximity using metadata capture timestamps (`TakenAtUtc` falling back to `FileCreatedAtUtc`):
- Items are sorted chronologically.
- A cluster boundary is drawn whenever the time gap between consecutive photos exceeds a configurable threshold (default: 24 hours).
- Clusters smaller than a minimum threshold (default: 5 photos) are filtered out to prevent single-shot days from cluttering suggestions.
- Representative cover photos are selected deterministically using a quality heuristic: Favorites > Higher Rating > Chronological midpoint photo.

### 2. Formatted Date Range Titles
Suggested album titles are formatted concisely based on cluster duration:
- Single-day event: `MMMM d, yyyy` (e.g., `August 15, 2024`).
- Multi-day event within the same month: `MMMM d–d, yyyy` (e.g., `July 12–16, 2024`).
- Multi-day event across different months in the same year: `MMMM d – MMMM d, yyyy` (e.g., `June 28 – July 3, 2024`).
- Multi-day event across years: `MMMM d, yyyy – MMMM d, yyyy` (e.g., `December 29, 2024 – January 3, 2025`).

### 3. Atomic Batch Album Creation (`IAlbumRepository.CreateWithItemsAsync`)
`IAlbumRepository` was extended with `CreateWithItemsAsync(string name, IReadOnlyList<long> mediaItemIds, CancellationToken cancellationToken = default)`.
`SqliteAlbumRepository` executes the insertion of the `album` row and all corresponding `album_item` rows in a single atomic SQLite transaction with immediate commit.

### 4. Interactive UX in AlbumsPage
- An **✨ Auto-detect events** action button in the Albums header triggers cluster detection across the user's libraries.
- Detected events are presented in an expandable horizontal card carousel at the top of `AlbumsPage`.
- Each suggestion card displays the cover thumbnail, formatted title, date range, photo count badge, a "Create album" button, and a dismiss ("✕") button.
- Clicking "Create album" persists the album immediately, adds it to the user's permanent albums grid, and removes the card from suggestions.
- Dismissing an event card removes it from the current session view without modifying the catalog.

## Consequences

- Users can organize thousands of uncataloged pictures into meaningful trip and event albums with a single click.
- Zero external dependencies introduced.
- Strict adherence to offline and non-destructive architectural constraints.
