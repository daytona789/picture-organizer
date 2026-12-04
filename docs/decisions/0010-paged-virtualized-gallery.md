# ADR 0010: Paged virtualized gallery and details view

## Context
Milestone 5 makes the catalog browsable: a fast grid of every Present image in a
library plus a details view for the selected picture. Constraints from the
architecture doc: paged projections, virtualized rows computed from viewport width,
bounded thumbnail loading, placeholders; no custom VirtualizingPanel until measurements
demand one.

## Decision

### Data access (`IGalleryQuery` / `SqliteGalleryQuery`)
- One read-only projection joins `media_item` × `media_metadata` × `thumbnail` (Grid)
  per page; the details variant additionally joins the Preview thumb and exposes GPS.
- Deterministic total order: dated items newest-first → items without a capture date
  last → media id descending as final tiebreak. Pages are therefore stable while the
  catalog is quiet; rescans may shift offsets by design.
- Filter: `status = 'Present'` and `UPPER(extension)` in the processable set. The set is
  serialized once into the query via SQLite's `json_each($extensions)` so
  `ImageFormats.ProcessableExtensions` remains the single source of truth (no drift
  between C# and SQL literals).
- Total count comes from the same WHERE clause; `HasMore = offset + returned < total`.

### UI composition (`GalleryViewModel` / `GalleryPage`)
- Pages of 200 entries load into tiles; tiles are re-chunked into rows of
  `floor(viewportWidth / 180px)` cells. The outer ListBox keeps WPF's stock
  `VirtualizingStackPanel` in Recycling mode over those rows, so only visible rows have
  containers — no custom panel was needed.
- Infinite scroll: the page translates `ScrollChanged` near-bottom events (2-row
  threshold) into `OnScrolledNearBottom()`; concurrent page loads are guarded.
- Thumbnails resolve to absolute cache paths; missing/corrupt files render a placeholder
  glyph instead of failing. Bitmaps decode with `CacheOption.OnLoad` and are frozen so
  file handles release immediately and cross-thread use stays safe.
- Clicking a tile fetches `FindDetailAsync` and fills a side details panel (preview
  image, camera, capture time, dimensions, GPS, folder); Close clears selection.

## Consequences
- Re-chunking on resize rebuilds row wrappers but reuses tile objects — cheap at
  catalog scale; measured revisit condition if huge libraries show churn cost.
- Stale thumbnails (source changed since generation) display their cached pixels until
  "Build Thumbnails" reruns; acceptable because artifacts are regenerable cache.

## Revisit conditions
- If scrolling janks on very large libraries, consider pre-decoded virtualized streams
  or a fixed-tile-size canvas.
- When timeline/search arrive, extract a shared query-builder instead of duplicating
  WHERE clauses across feature queries.
