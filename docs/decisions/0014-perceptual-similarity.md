# ADR 0014: Perceptual similarity

## Context
Milestone 9 finds pictures that *look* alike — resized or re-encoded copies of one
photo that exact-duplicate detection (ADR 0013) cannot see. Same product rules as
always: detection is strictly observational, review-only, nothing is deleted.

## Decision

### Hash: versioned 64-bit dHash ("dhash-64-v1")
Decode → auto-orient (bakes EXIF rotation so rotated copies match) → resize to 9×8
with area resampling → grayscale → 64 bits, one per horizontal neighbor pair where the
left pixel is brighter. Chosen over pHash (DCT) for simplicity and determinism at this
scale; dHash is size-invariant and robust to JPEG requantization within a few bits.
The algorithm version is stored with every hash; bumping it invalidates all rows at
once and they rehash on the next scan.

Known weakness, accepted for v1: uniform/flat images all produce near-zero hashes and
can false-positive into one group. Revisit conditions below.

### Cache: `perceptual_hash` table (migration 0009)
One row per media item: `algo_version`, `hash_hex`, plus the same staleness-stamp model
as content_hash/metadata/thumbnails. Freshness is judged against the **live file** at
scan time (size+mtime stat), not the catalog snapshot — identical rationale to ADR 0013.

### Clustering: union-find connected components
All hashes are loaded into memory as ulongs; every pair within the threshold's Hamming
distance unions a set. Groups of ≥2 members are review-worthy. Consequences, documented:
- **Transitivity:** A≈B and B≈C puts all three in one group even if A vs C exceeds the
  threshold. Acceptable for review UX; chains mirror how burst shots actually relate.
- **O(N²) comparisons** — fine to tens of thousands of pictures (popcount is cheap);
  multi-index banding (BK-tree / LSH) is the revisit path if libraries grow past that.

Thresholds map to max Hamming distance out of 64 bits and are user-selectable:
Tight ≤ 4, Balanced ≤ 8 (default), Loose ≤ 12. Tighter = fewer false positives;
looser catches crops and heavier edits at the cost of noise.

### Not a background job, same as duplicates
On-demand in-app operation with live progress and cancellation (ADR 0013 rationale
applies verbatim). Hashes persist incrementally, so interrupted scans resume cheaply.

### Review UX
Groups show member count, largest member's resolution, and bytes "beyond the largest
copy". Members render best-first by pixel count (largest version first — the usual
keeper), then file size, then id for determinism; the leader is visually flagged.
Member cards reuse the shared tile-card template introduced with this milestone
(one implicit DataTemplate for `MediaTileCardViewModelBase` in App.xaml, used by both
review pages).

## Consequences
- Similarity results are recomputed per run from cached hashes — no persisted groups.
- Undecodable files count as skipped and never fail a scan.
- Flat-image false positives are possible; the group header always shows enough context
  (thumbnails side by side) for the user to dismiss them instantly.

## Revisit conditions
- Libraries beyond ~50k pictures per scan → banded indexing instead of O(N²).
- User demand for flat-image handling → pre-filter via variance check before hashing.
- Better crop tolerance → pHash v2 under a new algo_version; old rows rehash untouched.
