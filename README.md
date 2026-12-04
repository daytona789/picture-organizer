# Picture Organizer

A Windows-only, privacy-first, offline photo organizer. Original photographs stay exactly where
they are; the application catalogs them in a local SQLite database and never modifies them.

## Status

Milestones 0–48 are complete: WPF shell, SQLite catalog and scanner, persistent job queue,
metadata/thumbnails (photos and video posters), paged gallery/timeline, tags/ratings/albums,
FTS5 search, exact duplicates, perceptual similarity, semantic search, LM Studio captions and
tags, face grouping, OCR, smart albums, Takeout ingestion, Places, video playback, batch
operations, catalog performance work, and the non-destructive organizer/exporter. The latest
passes stabilized the test suite (ADR 0048), added an append-only organizer operation journal
visible on the Organize page (ADR 0049), made the basket-wide batch commands cancellable
(ADR 0050), added per-photo batch progress and outcome reporting (ADR 0051), gave that
journal a retention policy: never automatic, with CSV export and an explicit confirmed clear
(ADR 0052), added a read-only verification sweep that re-checks recorded destinations on
disk by existence and size without ever claiming byte-for-byte identity (ADR 0053), gave
each journal row reveal-in-Explorer and copy-paths actions (ADR 0054), made every journal
entry reachable through an outcome filter and 25-row pages (ADR 0055), and scoped the
verification sweep to the rows actually in view so its summary matches the filter and page
(ADR 0056). See
`docs/roadmap.md` for the full list.

Optional AI features need model packs or a local LM Studio server; everything else works
offline with no account and no internet connection.

## Requirements

- Windows 10/11, x64
- .NET SDK 10.x (`global.json` pins the 10.0.4xx feature band)
- Visual Studio 2026 Community (free) with the **“.NET desktop development”** workload
  for F5 debugging and the XAML designer. CLI builds work with the SDK alone.

## Development workflow

1. Open `PictureOrganizer.sln` in Visual Studio 2026.
2. Confirm the toolbar shows **Debug** and **x64**, with `PictureOrganizer.App` as startup project.
3. Press **F5**. The window opens; no server, account, internet connection, or AI model needed.
4. Run tests from Test Explorer, or:

```powershell
./scripts/validate.ps1
```

## Solution layout

| Path | Purpose |
|---|---|
| `src/PictureOrganizer.App` | WPF shell, views, view models, composition root |
| `src/PictureOrganizer.Core` | Domain rules and abstractions (UI-free, plain net10.0) |
| `src/PictureOrganizer.Infrastructure` | SQLite data layer, scanning/jobs, thumbnails, filesystem, logging, AI clients |
| `tests/*` | xUnit test projects visible in Test Explorer |
| `database/migrations/` | Ordered SQL migrations |
| `test-media/` | Repository-owned fixtures; never your real photo collection |
| `docs/decisions/` | Architecture decision records |

Data locations (development builds): `%LOCALAPPDATA%\PictureOrganizer\Development\`.

## License

Proprietary, private project — see `docs/licensing.md` for third-party licenses.
