# Product requirements (condensed)

Picture Organizer catalogs photographs that remain in user-chosen Windows folders.
It never imports originals into a proprietary vault and never modifies them.

## Eventually the user can

- Select picture folders and scan them recursively (read-only).
- Browse a fast gallery and a chronological timeline.
- Search filenames, folders, tags, albums, notes, OCR text, and generated labels.
- Mark favorites, assign ratings and tags, build logical albums without copying files.
- Find exact duplicates and visually similar pictures — review-only, never auto-deleted.
- Optionally install local AI: natural-language photo search, captions, tag suggestions,
  and opt-in face grouping. All inference local.

## Must never require

User accounts, internet during normal use, cloud/local servers, database servers, paid APIs,
Python/Node/Java/Rust/Docker/CUDA, separately installed SQLite or AI runtimes.

## Initial media formats

JPEG, PNG, WebP first. HEIC/HEIF read-only support is planned once integration tests pass on
real iPhone files (HDR, gain maps, multiframe, rotated). No image writing of any kind.

## Data-safety rules (mandatory)

1. Originals stay in their folders; the catalog is an index, not an owner.
2. Scanning is read-only: no rotation, metadata rewrite, rename, move, or deletion.
3. Cache/database/index deletion never affects originals.
4. Duplicate/similarity results are review candidates, never automatic actions.
5. Missing ≠ deleted; one failed scan proves nothing.
6. No permanent-delete feature in early releases; future file mutation requires preview,
   confirmation, and an operation journal.

Full rules in `docs/security-and-privacy.md`.
