# ADR 0019: Production caption + tag-suggestion workflow

Date: 2026-08-24
Status: Accepted
Milestone: 13

## Context

Milestone 12 proved the LM Studio vision pipe end to end (ADR 0018): one stripped
preview in, strict-JSON caption + tag suggestions out, loopback only, fail soft.
What was still missing was the human side of the contract from docs/local-ai.md:
suggestions are advisory and must never touch the approved catalog without an
explicit human decision. This milestone turns that contract into a working
workflow.

## Decision

### Storage: `vision_suggestion` (migration 0011)

One table holds both kinds of advisory output:

- `kind` is `Caption` or `Tag`; `status` is `Pending`, `Accepted`, `Rejected`, or
  `Edited` (the last reserved for accept-with-modification in a future milestone).
- Pending rows are **replaceable scratch state**: a new "Describe with AI" pass
  deletes this picture's pendings and inserts fresh ones. Decided rows are the
  permanent human record and survive re-describes.
- Two partial unique indexes encode the invariants: at most one pending caption
  per picture, and at most one pending row per tag string (case-insensitive via
  `COLLATE NOCASE`, matching tag-name semantics). Decided rows stay free to
  repeat across passes.
- Rows cascade away with their media item; nothing survives picture removal.
- `model_id` records which local model produced a suggestion — provenance for
  later review.

### The only path from advisory to approved

Accepting a **tag** suggestion does exactly what manual tagging would have done:
find-or-create the tag, assign it to the media item, mark the suggestion
`Accepted`. Accepting a **caption** marks it accepted; the newest accepted caption
is displayed on the details panel but is never written into metadata. Rejecting
touches nothing outside this table. There is no auto-accept anywhere, and no bulk
operations in this milestone — batch flows wait until they can be explicitly
reviewed as a set.

The repository (`IVisionSuggestionRepository`) deliberately has no method that
writes to the catalog: mirroring happens in the view model, where the human's
click is, so the boundary between advisory and approved stays visible in code.

### UX surface: gallery details panel

One place, not five: the Gallery details panel gains an "AI suggestions" section —
a Describe button (disabled while a round trip runs), a busy bar, the accepted
caption if any, and suggestion rows with ✓ / ✕ actions. Status transitions happen
in place on the row ("✓ accepted" / "✕ dismissed"); accepted tags refresh the real
tag chips immediately. Search/Similar/Duplicates details panels keep their current
shape; widening the section to them is trivial later because the engine lives in
`PagedTileBrowserViewModelBase`.

### Guidance over failure

Before any preview is built, the describe flow checks `Describe()` facts:
server absent → "start LM Studio" guidance; server present but no model selected →
guidance naming `vision.json` and listing loaded models. Failures of the round
trip itself are plain-language status lines, never dialogs, never exceptions.

## Consequences

- AI output is auditable: every suggestion row records its model, creation time,
  and decision time. Nothing about a picture's approved state changes without a
  stored human decision behind it.
- Re-describing is cheap and non-destructive: pendings swap, decisions persist,
  and a rejected suggestion will not silently reappear unless a fresh pass
  suggests it again (at which point the human decides again).
- The assistant remains fully optional: with no `ILocalVisionAssistant`
  registered the commands are disabled and every other feature is unaffected.
- Known limits: captions are display-only (no search integration yet); there is
  no inline edit-before-accept yet (`Edited` status is schema-ready); batch
  describe/decide waits for a reviewed-batch milestone.

## Revisit when

- Users want captions searchable → index accepted captions into FTS or a
  dedicated column, behind a migration + algo-versioned reindex.
- Inline edit-before-accept lands → wire the UI to the existing `Edited` status.
- Batch flows arrive → they must render the exact set of pending suggestions for
  explicit review before anything is mirrored into the catalog.
