# ADR 0043: Places & Offline Geolocation Explorer

## Context
A major dimension of personal photo collections is **Where**: exploring photos by geographical locations, trips, countries, and cities.
Most photo organizers either:
1. Leak user location data to cloud geocoding endpoints (Google Maps Geocoding API, Mapbox, Nominatim/OSM over HTTPS), violating our privacy-first, zero-cloud baseline.
2. Or leave raw latitude and longitude numbers inaccessible and unclustered, preventing users from browsing photo memories by destination.

## Decisions

### 1. 100% Offline Reverse-Geocoding Engine (`OfflineReverseGeocoder`)
- Implemented `OfflineReverseGeocoder` in `PictureOrganizer.Infrastructure.Places`.
- Embeds a curated global spatial dataset of major world cities and metropolitan hubs across all continents.
- Computes nearest-neighbor distance using spherical Haversine trigonometry:
  $$d = 2R \arcsin\left(\sqrt{\sin^2\left(\frac{\Delta\phi}{2}\right) + \cos\phi_1\cos\phi_2\sin^2\left(\frac{\Delta\lambda}{2}\right)}\right)$$
- Operates strictly in-memory in microseconds without any HTTP/network sockets or external runtime dependencies.
- Returns resolved `GeoPlace(CountryCode, CountryName, AdminRegion, CityName)`.

### 2. SQLite Place Index & Synchronization (`media_place`)
- Added database migration `0019_places_index.sql`:
  - Table `media_place` stores `media_item_id`, `country_code`, `country_name`, `admin_region`, `city_name`, `latitude`, `longitude`.
  - Indexed by `country_name` and `(country_name, city_name)`.
- Integrated `SqliteMediaPlaceRepository` with automatic sync (`SyncUnindexedPlacesAsync`) to dynamically index both newly cataloged photos and existing catalog entries having GPS coordinates.
- Integrated into `MediaProcessingService` during scan/metadata extraction passes.

### 3. Geographical Hierarchy Aggregation (`SqlitePlacesQuery`)
- Aggregates media items into a 2-level geographical hierarchy: `Countries` -> `Cities` -> `Photos`.
- Extracts representative cover thumbnails for each country and city.
- Provides paged gallery photo queries matching selected locations.

### 4. Interactive Places UI (`PlacesViewModel` & `PlacesPage.xaml`)
- Added dedicated `Places` page to the primary sidebar navigation (`📍` icon, `COLLECTIONS` group).
- Multi-tier visual navigation:
  - Country cards view with photo counts, city counts, and cover imagery.
  - City cards view with breadcrumb backtracking (`🌍 All Places › Country › City`).
  - Integrated photo grid with video duration badges and selection inspector.
- Inspector / Details panel enhancement:
  - Displays resolved City and Country names alongside decimal coordinates.

## Consequences
- Users can naturally explore their photo library by destinations and cities completely offline.
- Zero API keys, zero network telemetry, zero third-party cloud mapping services.
- Original photo files remain strictly read-only and untouched.
