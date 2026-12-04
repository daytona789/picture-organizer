# ADR 0032: Intelligent Auto-Suggest Album Generator

Date: 2026-09-14
Status: Accepted
Milestone: 26

## Context

Following the initial release of gap-based temporal clustering (ADR 0028) and dynamic smart albums (ADR 0029), users requested a richer, state-of-the-art auto-suggest album generation system that combines:
1. Multi-dimensional event clustering utilizing true capture dates (`DateTakenUtc`) from EXIF rather than filesystem timestamps alone.
2. Semantic title generation recognizing calendar holidays (Christmas, New Year's, Halloween, 4th of July), AI vision scenes/themes (Beach, Nature, Skiing, Concerts, Camping, Food), dominant folder names, and recognized people.
3. Curated categorization: Trips, Outings, People highlights, "Best of [Year]", and Seasonal/Holiday collections.
4. Flexible temporal granularity presets (Standard 24h, Day Outings 8h, Vacations & Trips 48h).
5. Category filtering chips for instant browsing across suggested album types.
6. The choice to save suggestions either as static snapshot albums or as dynamic, self-updating Smart Albums (`⚡ Smart`).
7. Intelligent hero cover selection prioritizing favorites, 4★/5★ ratings, and photos with detected faces.

## Decisions

### 1. Domain Entities & Interfaces
- Extended `EventCluster` with optional properties:
  - `Category`: string? ("Trip", "Outing", "People", "Best Of", "Holiday", "Season")
  - `Subtitle`: string? (e.g. "15 favorites & top-rated photos" or "July 12–16, 2024 • 42 photos")
  - `SmartCriteria`: `SmartAlbumCriteria?` (when populated, allows 1-click dynamic smart album creation)
- Added `AlbumClusteringItem` record in `PictureOrganizer.Core.Abstractions`:
  - Contains `MediaItem`, `DateTakenUtc`, `GpsLatitude`, `GpsLongitude`, `VisionTags`, `PeopleNames`, `ThumbnailRelativePath`, and computes `EffectiveTimestampUtc` prioritizing `DateTakenUtc` over `LastWriteTimeUtc`.
- Added `IAlbumSuggestionService` in `PictureOrganizer.Core.Abstractions` and implemented `AlbumSuggestionService` in `PictureOrganizer.Infrastructure.Clustering`:
  - Batches present media items with metadata, thumbnails, accepted/pending vision suggestions, and tagged person faces in efficient SQLite queries.
  - Produces temporal clusters, annual "Best of [Year]" smart collections, and "Photos with [Person]" highlight albums.

### 2. Semantic Title & Category Generation (`SemanticTitleGenerator`)
- Deterministic holiday matching across multi-day and single-day events (Christmas, New Year's, Thanksgiving, Halloween, Independence Day, Valentine's Day).
- AI Vision scene recognition mapping vision tag frequencies to canonical theme titles (e.g. Beach Trip, Nature Outing, Ski & Snow Trip, Concert & Music Event, Dining & Food Outing).
- Folder name heuristics identifying meaningful event directory names while filtering generic camera names (DCIM, Camera, Photos).
- Dominant people detection generating titles such as "Trip with Alice · July 2024" or "Photos with Alice".

### 3. Hero Cover Selection
- Cluster cover photo chosen through priority heuristic:
  1. Favorite photo (`IsFavorite == true`).
  2. Highest rated photo (>= 4 stars).
  3. Photo containing detected people or faces.
  4. Chronological center photo of the cluster.

### 4. Albums UI Integration (`AlbumsPage.xaml` & `AlbumsViewModel`)
- Granularity ComboBox: Standard (24h), Day Outings (8h), Vacations & Trips (48h).
- Category Filter Chips ListBox: All, Trips, Outings, People, Best Of, Holidays & Seasons.
- Suggestion Cards:
  - Category badge chip (e.g. `🏖️ Trip`, `👥 People`, `⭐ Best Of`, `🎄 Holiday`).
  - Subtitle with photo count, date range, or highlight details.
  - "⚡ Smart" button for eligible collections to save as dynamic smart album.
  - "Create album" button to save as static album.
  - "✕" button to dismiss from current suggestion feed.

## Consequences

- The album auto-suggest system is completely offline, privacy-first, and read-only with respect to original photos.
- Users can instantly discover curated collections from their catalog with zero manual tagging effort.
- Zero new third-party dependencies introduced.
