# Architecture

## Layers and enforced boundaries

```
WPF View  →  ViewModel  →  application service / use case  →  repository or abstraction
                     (Core interfaces)                      (Infrastructure implements)
```

| Project | TFM | May reference | Contains |
|---|---|---|---|
| `PictureOrganizer.Core` | `net10.0` | nothing | Domain rules, value objects, abstractions. **Cannot** use WPF/SQLite/Magick by construction. |
| `PictureOrganizer.Infrastructure` | `net10.0` | Core | Filesystem, path resolution, local logging; later: SQLite, scanning, metadata, thumbnails, hashing, AI clients. |
| `PictureOrganizer.App` | `net10.0-windows` (UseWPF) | Core, Infrastructure | Views, ViewModels, DI composition root, navigation. |

Rules:

- Views never execute SQL, enumerate files, decode images, read metadata, run inference,
  or mutate originals.
- ViewModels never touch `SqliteConnection`, `MagickImage`, ONNX sessions, directories, or
  business logic beyond presentation state.
- Application services coordinate use cases, validate requests, own transaction boundaries,
  schedule durable work, and return typed results.

## MVVM policy

Pragmatic MVVM with CommunityToolkit.Mvvm (`ObservableObject`, `[ObservableProperty]`,
`[RelayCommand]`). Commands prevent double execution; async commands expose running state;
no swallowed exceptions in `async void`. Code-behind is limited to view-specific behavior.

## Data locations

- Development: `%LOCALAPPDATA%\PictureOrganizer\Development\`
- Released:    `%LOCALAPPDATA%\PictureOrganizer\`
- Subdirectories: `data/ cache/ cache/thumbnails/ logs/ models/ backups/ exports/`

The catalog database must never live inside a photo library, on a network share, or inside a
synced folder (OneDrive/Dropbox). Originals may; the database may not.

## Planned subsystems (implemented per milestone)

- **Scanning:** scan-generation records; unchanged detection via normalized path + size + UTC
  last-write time; missing files only marked after successful full enumeration; resumable with clear
  progress indicators (`[Verifying]` vs `[Indexing]`) avoiding user confusion on rescans (ADR 0007, ADR 0040).
- **Background work:** persistent SQLite jobs + job checkpoints; `System.Threading.Channels` as a
  non-durable execution detail; bounded concurrency; startup recovery and one-click retry/resume
  from progress checkpoints; high-performance batch file-stamp lookups for instantaneous thumbnailing pre-checks (ADR 0008, ADR 0040).
- **Metadata:** MetadataExtractor behind `IMetadataReader`; capture-date precedence
  DateTimeOriginal → CreateDate → container date → filename (explicit feature) → file mtime.
- **Thumbnails:** Magick.NET x64 behind `IThumbnailGenerator`; 256/768px long edge; EXIF
  orientation applied; stored as files keyed by media id + size + mtime + algorithm version.
- **Gallery:** paged projections, virtualized rows computed from viewport width, bounded
  thumbnail loading, placeholders; no custom VirtualizingPanel until measurements demand it.
- **Search:** SQLite FTS5 (bundled with Microsoft.Data.Sqlite) plus structured filters later.
- **AI:** three levels — deterministic C#; ONNX Runtime embeddings for bulk indexing; optional
  LM Studio vision assistant for rich enrichment (see `docs/local-ai.md`).
- **File organization & export:** non-destructive safe copy behind `IFileOrganizerService`;
  folders structured by capture date (EXIF / mtime fallback); an existing destination is
  skipped only after a byte-for-byte content comparison, otherwise the copy is written under a
  suffix; originals strictly untouched. Every actual copy attempt is appended to the
  append-only `file_operation` journal and shown on the Organize page (ADR 0031, ADR 0047,
  ADR 0049). The journal is never pruned automatically: the page shows the total row count,
  offers a CSV export plus an explicit, confirmed full clear (ADR 0052), can re-check the
  destinations of the rows currently in view on disk with a strictly read-only
  existence-and-size sweep that never claims identity (ADR 0053, ADR 0056), and lets a selected
  row be revealed in Explorer (falling back to its folder when the file is gone) or have its
  paths copied through App-level `IShellService` / `IClipboardService` abstractions (ADR 0054).
  The list loads 25 rows per page with an outcome filter and a filter-aware total, so every
  journal entry is reachable without loading the table (ADR 0055).
- **UI theming & styling:** Windows-native WPF Fluent Dark theme (`Fluent.Dark.xaml`, `ThemeMode.Dark`)
  enforced on startup; central tokens defined in `App.xaml` (canvas `#0D0E11`, cards `#1A1C22`, text `#F3F4F6`),
  ensuring high contrast irrespective of host OS Light/Dark theme configuration (ADR 0033, ADR 0039).
- **UI texture caching & memory management:** Two-tier in-memory LRU cache (`BitmapLruCache`) bounded by
  item count (1,200) and unmanaged memory footprint (192 MB) with weak-reference rescuing tier; delegates
  via `ImagePathToBitmapConverter` with `BitmapCacheOption.OnLoad` and `.Freeze()` to ensure smooth 60fps scrolling
  and zero native heap memory bloat across 100k+ photo libraries (ADR 0041).
- **Video processing & poster thumbnailing:** Built-in Windows Shell `IShellItemImageFactory` via
  `ShellVideoThumbnailGenerator` and Windows Shell Property System (`PKEY_Media_Duration`, `PKEY_Media_DateEncoded`);
  supports MP4, MOV, M4V, AVI, MKV, WMV, WebM without external ffmpeg dependencies; duration overlays in gallery and search (ADR 0042).
- **Places & offline geolocation explorer:** 100% offline reverse-geocoding via `OfflineReverseGeocoder` using
  spherical Haversine nearest-neighbor lookups; persists resolved countries and cities to `media_place` (migration 0019);
  hierarchical country/city exploration with cover thumbnails, search filters, and GPS location details without any cloud APIs (ADR 0043).
- **In-app video playback & modal player:** Domain service abstraction `IVideoPlayerService` (Core) paired with
  `VideoPlayerViewModel` and native WPF `MediaElement` modal viewer (`VideoPlayerModal`) in App; hardware-accelerated playback
  via Windows Media Foundation, double-click tile launching, scrub slider, ±5s jump buttons, mute/volume, and keyboard shortcuts
  (Space, Esc, M, Arrows) with zero third-party codecs or external binaries (ADR 0044).
- **Multi-selection & batch operations:** Multi-select state and commands centralized in `PagedTileBrowserViewModelBase`
  with top-left checkmark badges on photo tiles, Ctrl-click toggling, `Ctrl+A` select-all, and `Esc` deselect.
  Paired with floating bottom batch action bar for batch favoriting, star rating, tagging, and album assignment.
  Underlying repository operations (`SetFavoritesAsync`, `SetRatingsAsync`, `AssignToMediaItemsAsync`, `AddItemsAsync`)
  execute inside single atomic SQLite transactions with zero cloud telemetry and zero disk mutations to original files (ADR 0045).
  Batch commands are cancellable: one batch runs at a time (`IsBatchRunning`), the bar offers a Cancel button while it runs,
  and cancellation reports whether the atomic write rolled back ("no photos were changed") or had already committed
  (view refresh interrupted) (ADR 0050). Bulk writes now return `BulkWriteResult` (changed vs skipped ids), so the bar shows
  an indeterminate bar during the atomic write, per-photo progress during the read-back refresh, and the names of skipped or
  unrefreshed photos after it finishes (ADR 0051).

