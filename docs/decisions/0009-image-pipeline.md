# ADR 0009: Image metadata and thumbnail pipeline

## Context
Milestone 4 turns the indexed catalog into a usable photo catalog: every image needs
descriptive metadata (camera, capture date, orientation, GPS) and bounded-size thumbnails
for the future gallery — without ever writing to user files.

## Decision

### Libraries
- **MetadataExtractor 2.9.3** behind `IMetadataReader` for EXIF/XMP/GPS observation.
- **Magick.NET-Q8-AnyCPU 14.16.0** behind `IThumbnailGenerator` for decoding and rendering.
- Q8 (not Q16): thumbnails and later hashes do not need 16-bit channels; halves memory.
- AnyCPU (not x64 as sketched in docs/architecture.md): bundles per-architecture natives,
  so WPF app and test hosts run under default AnyCPU without PlatformTarget changes.
  Revisit only at packaging time if installer size matters.

### Pipeline (`MediaProcessingService`)
- One pass per library over `Present` items whose extension is in `ImageFormats`
  (.jpg/.jpeg/.png/.webp/.heic/.heif/.avif).
- An item is **current** when stored source size + last-write-UTC still match the
  media_item row; otherwise it is reprocessed. Reruns are near no-ops; interrupted runs
  resume where they stopped because "pending" is recomputed from scratch each run.
- Per item: read EXIF facts; render Grid (256 px) and Preview (768 px) JPEG q85
  derivatives into `ThumbnailCacheDirectory\<itemId % 100>\<id>-v1-<variant>.jpg`;
  upsert `media_metadata` + `thumbnail` rows.
- Thumbnails are auto-oriented (EXIF rotation baked in), stripped of all metadata, and
  never upscaled. Originals are opened read-only; nothing is ever written beside them.
- Capture-date precedence: DateTimeOriginal → IFD0 DateTime → XMP CreateDate → file mtime.
  EXIF times carry no zone and are stored UTC-labeled as-is (documented approximation;
  per-camera offset handling is out of scope until a real-world mis-sort appears).
- Failure semantics: corrupt/undecodable file = exactly one warning, item skipped,
  run succeeds. Whole-run failure only when the cache directory cannot be created/read.

### Empirical findings (verified against 14.16.0 on this machine)
- `image.SetAttribute("exif:Make", …)` does NOT survive JPEG writes; only an attached
  `ExifProfile` does — and even then Orientation tags are dropped by the writer.
  Consequence: **EXIF rotation could not be integration-tested with synthesized files.**
  The AutoOrient path runs unconditionally; verification against real camera files joins
  HEIC on the manual checklist below.
- AVIF decode AND encode work in this build, so AVIF round-trip tests run in CI-like tests.

### Job integration
New `BackgroundJobKind.Thumbnails` flows through the existing queue (ADR 0008) unchanged:
recovery, cancellation, progress persistence apply verbatim. Migration 0005 widens the
`kind` CHECK by table rebuild (SQLite cannot alter CHECK constraints).

## Manual verification checklist (deferred, requires real devices/files)
1. Real iPhone HEIC: decode + metadata via this exact package version.
2. Real camera JPEG with orientation 6/8: confirm rotated dimensions in metadata.

## Consequences
The gallery can rely on `thumbnail` rows plus relative paths under a regenerable cache.
Deleting the cache directory loses nothing but requires one "Build Thumbnails" rerun.

## Revisit conditions
If gallery load shows decode cost matters, batch both variants into one decode pass.
If EXIF time zones prove wrong for a user's library, add offset handling behind a setting.
