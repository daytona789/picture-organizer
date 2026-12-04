# ADR 0017: Production semantic search

## Context
Milestone 11 turns the Milestone-10 spike (ADR 0016) into a product feature: search
photos by what they show, entirely offline. The optional-model principle is preserved —
every existing feature works identically with no model pack installed.

## Decision

### Catalog: `image_embedding` table (migration 0010)
One row per picture: `algo_version` ("clip-vit-b32-512-v1"), `vector` (little-endian
float32 BLOB), plus the standard staleness stamps (`source_file_size_bytes`,
`source_last_write_time_utc`, `indexed_at_utc`). Freshness is judged against the LIVE
file at indexing time and a version change invalidates everything at once — the same
model as content_hash/perceptual_hash (ADRs 0013/0014). FK cascades on media_item
deletion; no original file is ever touched.

### Indexing: incremental, on demand, inside the search flow
`ISemanticIndexer.IndexAsync(libraryId)` embeds only Present processable files lacking
a fresh vector; an already-complete index finishes almost instantly. The Search page's
AI mode runs this automatically before its first query of a session ("Building AI
index… N/M pictures embedded"), so users never manage index state manually. A missing
model pack short-circuits into setup guidance instead of work or errors.

### Query path: cosine ranking in C#, filters in SQL
`SearchRequest.SemanticText` routes `SqliteSearchQuery` to the semantic branch:
embed the query once → one streaming pass over the library's vectors computing cosine
similarity → keep matches at or above **0.2** (documented CLIP floor) → sort by
similarity desc, id desc → fetch gallery projections for just the requested page.
Structured filters (favorites/rating/tag/library/status/extension) apply in SQL *before*
similarity math, preserving AND semantics from structured mode. Results reuse the
gallery projection, so tiles/details are shared with every other browse page.

### UX: explicit "AI meaning" mode on the Search page
A toggle switches between name matching (FTS, ADR 0012) and meaning matching; the AI
box applies on Enter/button like structured text, while instant-rerun filters behave the
same in both modes. Toggling alone never triggers work.

### Concurrency fix surfaced by tests: MarshaledProgress<T>
System.Progress<T> silently falls back to thread-pool delivery when constructed without
an ambient SynchronizationContext, which let late progress reports clobber terminal
status messages (observed as intermittent test failures since Milestone 8's fast-scan
paths). All three scanning view models now deliver progress through
`MarshaledProgress<T>` — reports enter the same FIFO marshal queue as terminal status
writes, making ordering deterministic in production (Dispatcher) and tests (inline).
Eight consecutive clean suite runs verify the flake is gone.

## Consequences
- Embeddings are derived cache data: recomputable, versioned, never authoritative.
- First-run indexing cost scales with unindexed pictures (~10–30 ms/image CPU for
  ViT-B/32); later searches skip straight to ranking.
- The similarity floor trades recall for precision; unrelated photos rarely exceed 0.2
  cosine under CLIP, but flat/graphic images can cluster — same caveat as ADR 0014.

## Revisit conditions
- Libraries beyond memory-friendly vector scans (~100k rows) → quantized vectors or an
  ANN structure; interface unchanged.
- Model upgrade → new algo_version + pack folder; old vectors recompute lazily.
- GPU/DirectML benchmark wins recorded in ADR 0016 apply transparently here.
