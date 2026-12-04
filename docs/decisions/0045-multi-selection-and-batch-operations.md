# 0045. Multi-Selection & Batch Operations

- **Status:** Accepted
- **Date:** 2026-10-18
- **Milestone:** 37

## Context

When curating large photography collections, users need to perform operations—such as tagging, rating, favoriting, and adding photos to albums—across multiple items simultaneously. Previously, Picture Organizer only supported single-item operations within the details panel, which required opening each picture individually.

Key architectural and product constraints:
- **Original Photographs are sacred:** All batch operations must be strictly non-destructive (affecting catalog metadata in SQLite only; never touching or modifying original files on disk).
- **Offline & Privacy-First:** No cloud services or telemetry.
- **Dependency Gate:** Zero new NuGet packages. Utilize native WPF mechanisms, CommunityToolkit.Mvvm, and existing SQLite abstractions.
- **Performance:** Bulk operations on hundreds or thousands of selected photos must execute efficiently without issuing $O(N)$ separate database transactions or freezing the UI.
- **Responsive UX:** Selection should support Ctrl-click, select-all (`Ctrl+A`), deselect (`Esc`), and persistent selection checkmark badges on tile hover/selection, paired with a floating batch action bar.

## Decision

1. **Repository Abstractions & Atomic Transactions:**
   - Extended `IMediaItemRepository` with `SetFavoritesAsync(IReadOnlyList<long> ids, bool isFavorite)` and `SetRatingsAsync(IReadOnlyList<long> ids, int? rating)`.
   - Extended `ITagRepository` with `AssignToMediaItemsAsync(IReadOnlyList<long> mediaItemIds, long tagId)`.
   - Extended `IAlbumRepository` with `AddItemsAsync(long albumId, IReadOnlyList<long> mediaItemIds)`.
   - In SQLite infrastructure implementations (`SqliteMediaItemRepository`, `SqliteTagRepository`, `SqliteAlbumRepository`), all batch commands wrap operations inside a single SQLite transaction (`connection.BeginTransactionAsync()`) using parameterized queries and `INSERT OR IGNORE` where appropriate to guarantee atomicity and sub-10ms execution.

2. **Unified Paged View-Model State:**
   - Centralized multi-selection state in `PagedTileBrowserViewModelBase`:
     - `SelectedTiles` (`ObservableCollection<GalleryTileViewModel>`)
     - `SelectedCount` (`int`)
     - `IsMultiSelectActive` (`bool`)
     - `BatchTagName` (`string`)
     - `BatchRatingChoice` (`int?`)
     - `BatchSelectedAlbumToAdd` (`AlbumSummary?`)
   - Added batch commands:
     - `ToggleTileSelectionCommand`
     - `SelectAllCommand`
     - `ClearSelectionCommand`
     - `BatchToggleFavoriteCommand`
     - `BatchSetRatingCommand`
     - `BatchAddTagCommand`
     - `BatchAddToAlbumCommand`
   - Added support for Ctrl-clicking on tiles to toggle individual selection without clearing the multi-selection set. Normal left-click retains standard single-item details panel selection while clearing multi-select.

3. **Modern Fluent Dark UI Integration:**
   - Updated `GalleryPage.xaml` and `SearchPage.xaml`:
     - Tile checkmark badge: A circular checkmark button in the top-left corner of each tile with high-contrast semi-transparent styling when unselected and accent-blue checkmark when selected.
     - Floating batch action bar: A floating, pill-shaped command bar centered at the bottom of the viewport with drop-shadow styling, displaying the selection count, Favorite toggle, Star rating picker, Tag input box, Album picker, and Clear button.
     - Keyboard shortcuts: Bound `Ctrl+A` to `SelectAllCommand` and `Escape` to `ClearSelectionCommand` at the page level.

## Consequences

- **Positive:**
  - Users can batch favorite, rate, tag, and organize dozens or hundreds of photos in a single click.
  - SQLite transactions keep batch database updates atomic and fast.
  - Zero added packages, maintaining lightweight footprint and strict layer boundaries.
  - Gallery and Search pages both share identical batch selection capabilities without duplicate code.
- **Negative / Trade-offs:**
  - Selecting all items selects all loaded items across currently rendered rows; scrolling to load further pages appends newly loaded items as unselected by default.
