# Roadmap

One milestone at a time. Do not skip ahead without explicit instruction.

| # | Milestone | Status |
|---|---|---|
| 0 | Visual Studio 2026 + WPF foundation, navigation shell, Diagnostics, local logging, tests | **complete** |
| 1 | SQLite via Microsoft.Data.Sqlite, ordered migrations, library/media tables, repository tests | **complete** |
| 2 | Library folder selection, deterministic recursive scanner | **complete** |
| 3 | Persistent jobs, cancellation, recovery | **complete** |
| 4 | Metadata extraction + thumbnails (JPEG/PNG/WebP; HEIC/HEIF/AVIF read-only after integration tests) | **complete** |
| 5 | Paged, virtualized gallery and details view | **complete** |
| 6 | Timeline, favorites, ratings, tags, albums | **complete** |
| 7 | FTS5 + structured search grammar | **complete** |
| 8 | Exact duplicate detection (size grouping → SHA-256 → review groups) | **complete** |
| 9 | Perceptual similarity (documented hash, versioned, review-only) | **complete** |
| 10 | Semantic search technical spike (ONNX Runtime CPU) | **complete** |
| 11 | Production semantic search | **complete** |
| 12 | LM Studio vision-enrichment spike (see docs/local-ai.md acceptance criteria) | **complete** |
| 13 | Production caption + tag-suggestion workflow | complete (ADR 0019) |
| 14 | Face-grouping spike — YuNet + SFace (Apache-2.0), license gate cleared | complete (ADR 0020) |
| 15 | Production face grouping and People workflow | complete (ADR 0021) |
| 16 | Face details & photo person tagging workflow | complete (ADR 0022) |
| 17 | Local OCR technical spike — PP-OCR (Apache-2.0) | complete (ADR 0023) |
| 18 | Production OCR extraction & full-text search integration | complete (ADR 0024) |
| 19 | Background job queue integration for OCR indexing & bulk processing | complete (ADR 0025) |
| 20 | Catalog backup, vacuum, and export utilities | complete (ADR 0026) |
| 21 | Standalone packaging, release distribution, and performance profiling | complete (ADR 0027) |
| 22 | Event & trip auto-clustering (auto-suggested albums) | complete (ADR 0028) |
| 23 | Smart & dynamic saved albums (rules-based albums) | complete (ADR 0029) |
| 24 | Batch background AI vision tagging (LM Studio queue across libraries) | complete (ADR 0030) |
| 25 | Non-destructive file organizer & exporter (safe copy to YYYY/MM structures) | complete (ADR 0031) |
| 26 | Modern Fluent Dark UI redesign (macOS/Win11 aesthetics, theme system) | complete (ADR 0033) |
| 27 | Google Photos Takeout ingestion & sidecar metadata restoration | complete (ADR 0034) |
| 28 | Filename date extraction & fallback recovery (fix timeline jumps) | complete (ADR 0035) |
| 29 | LM Studio live connection badge & one-click server launcher | complete (ADR 0036) |
| 30 | Google Photos Takeout folder-to-album auto-importer | complete (ADR 0037) |
| 31 | Hardware-accelerated GPU inference (DirectML) & multi-threaded thumbnails | complete (ADR 0038) |
| 32 | Scan resume, checkpointing, and incremental progress recovery | complete (ADR 0040) |
| 33 | Memory management & cache eviction policy for ultra-large library browsing | complete (ADR 0041) |
| 34 | Video thumbnailing and duration indexing (native Windows Shell / WMF) | complete (ADR 0042) |
| 35 | Places & offline geolocation explorer (offline reverse geocoding, city/country hierarchy) | complete (ADR 0043) |
| 36 | In-app video playback preview & frame viewer (native MediaElement modal player) | complete (ADR 0044) |
| 37 | Multi-selection & batch operations (Ctrl/Shift select, checkmark badge, batch tag/rating/album/favorite) | complete (ADR 0045) |
| 38 | Catalog data-layer performance pack (pooling, capture-date index, batched scan writes, RETURNING ids) | complete (ADR 0046) |
| 39 | Data-safety and shutdown hardening (content-verified organizer skips, backup/export overwrite guards, deadlock-free exit, stale selection races) | complete (ADR 0047) |
| 40 | Test stabilization (synchronous progress collection, no sleep-based synchronization, load-tolerant timeouts) | complete (ADR 0048) |
| 41 | Append-only organizer operation journal (per-copy audit rows, journal card on the Organize page) | complete (ADR 0049) |
| 42 | Cancellable basket-wide batch commands (cooperative cancel, one batch at a time, committed-vs-rolled-back reporting) | complete (ADR 0050) |
| 43 | Batch progress and per-photo outcome reporting (two-phase progress bar, changed/skipped/not-refreshed counts and names) | complete (ADR 0051) |
| 44 | Operation-journal retention policy (never automatic, visible row count, CSV export, explicit confirmed clear) | complete (ADR 0052) |
| 45 | Read-only operation-journal verification (bounded destination existence & size check, discrepancy summary) | complete (ADR 0053) |
| 46 | Journal row actions (select a copy, reveal it in Explorer with folder fallback, copy its paths) | complete (ADR 0054) |
| 47 | Journal filtering and paging (outcome filter, 25-row pages, filter-aware totals, page actions) | complete (ADR 0055) |
| 48 | Verification follows the visible rows (verify the filtered page instead of a fixed newest-200 window) | complete (ADR 0056) |

## Definition of done (every milestone)

1. Solution opens in VS 2026; NuGet restore succeeds.
2. Debug|x64 builds; F5 starts the app (verified in IDE when available).
3. All tests pass; Test Explorer shows them.
4. Release|x64 builds; `dotnet format --verify-no-changes` passes.
5. No new dependencies outside the milestone's approved list.
6. Documentation and decision records updated; known limitations reported.
7. Features explicitly excluded remain unimplemented.
