# ADR 0012: FTS5 full-text search + structured filters

## Context
Milestone 7 adds search across each library: free text over file and folder names,
combined with structured filters (favorites, minimum rating, tag). The architecture
doc already commits to SQLite FTS5 bundled with Microsoft.Data.Sqlite — no new
dependency.

## Decision

### Index design
- `media_fts` is an **external-content FTS5 table** (`content='media_item'`,
  `content_rowid='id'`) indexing `file_name` and `directory_path`.
- Migration 0007 creates it with AFTER INSERT/DELETE/UPDATE triggers plus a one-shot
  `rebuild`, so pre-existing catalogs are indexed on upgrade and repositories stay
  plain SQL — no index bookkeeping in C#.
- External content avoids duplicating row data; the media_item table remains the only
  source of truth.

### Query semantics (grammar v1)
- User text is split on whitespace into terms; **all terms must match** (implicit AND).
- Each term becomes a quoted prefix phrase (`"term"*`): word-start matching, so
  "japan" finds "Japan2024" and "IMG" finds "IMG_0001". Mid-word substrings do not
  match (that would need the trigram tokenizer; revisit if users ask).
- **Hostile input is neutralized by construction**: quotes are escaped by doubling,
  all other FTS5 syntax (OR/AND/NOT/NEAR, column filters, parens) is never interpreted
  because user text only ever appears inside quoted phrases. Punctuation-only tokens
  are dropped.
- MATCH is emitted as a top-level AND conjunct or omitted entirely (FTS5 rejects it
  inside OR branches).
- Structured filters AND-combine via plain SQL parameters: favorites-only, minimum
  rating (`rating >= N`), tag membership (EXISTS on media_tag).
- Empty text with no active filters lists the whole library — search doubles as a
  filtered browser.
- Ordering matches the gallery contract (dated newest-first, undated last, id desc)
  instead of bm25 relevance: photo browsing is chronological by convention here.

### App layer
- Extracted `PagedTileBrowserViewModelBase`: paging, viewport row-chunking, details
  panel, and favorite/rating/tag/album editing are shared; GalleryViewModel now only
  supplies its page source, SearchViewModel adds filter state. Timeline stays separate
  (headers interleave with tiles).
- Filter UX: favorite/rating/tag changes re-run immediately; text applies on Enter or
  the Search button (no per-keystroke queries).
- Results reuse the gallery projection (`GalleryEntry`), so tiles, thumbnails, and the
  details panel behave identically to browsing.

## Consequences
- One index per catalog covers every library; queries always scope by `library_id`.
- Renaming files is impossible by policy, so UPDATE-trigger churn is rare in practice;
  the trigger exists for correctness of path normalization changes.
- No search history or analytics — privacy-first stands.

## Revisit conditions
- Mid-word substring needs → trigram tokenizer variant behind the same interface.
- Users need saved searches → store named query objects (new tables, new ADR).
- Multi-library search → widen scoping parameter then.
