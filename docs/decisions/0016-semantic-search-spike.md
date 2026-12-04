# ADR 0016: Semantic search technical spike (Milestone 10)

## Context
Level 2 of the AI constitution (docs/local-ai.md): ONNX Runtime embeddings for bulk,
offline semantic indexing and natural-language search over the picture catalog.
This milestone de-risks the hard parts before Milestone 11 wires them into the product:
dependency adoption, model-pack acquisition/layout, text tokenization in pure C#, image
preprocessing fidelity, and the failure model when no model is installed.

## Decisions

### Dependency: Microsoft.ML.OnnxRuntime 1.22.0 (CPU)
MIT, Microsoft-maintained, pre-approved in docs/licensing.md and dependency-policy.md.
Pinned centrally like every other package. CPU execution provider only at spike time;
the user's RTX A500 can be evaluated later via DirectML or the GPU package without API
changes (same `InferenceSession` surface). No other new dependencies.

### Model pack: CLIP ViT-B/32, never bundled
Expected on-disk layout under `%LOCALAPPDATA%\PictureOrganizer\{Development\}models\`:

```
clip-vit-b32-onnx/
    model.onnx      (image+text dual encoder, 512-dim projected embeddings)
    vocab.json      (BPE vocabulary, 49408 entries)
    merges.txt      (BPE merge ranks)
```

Acquisition is a documented manual step (ADR 0016 setup section below): the app never
downloads anything by itself, matching the no-network-at-runtime constitution. Model
weights carry their own license; the exact repository, file hashes, and terms must be
recorded here before Milestone 11 ships to anyone but the developer.

### Text leg: hand-written byte-level BPE tokenizer
`ClipTextTokenizer` ports the reference algorithm to pure C#: bytes-to-unicode mapping,
lowercasing + whitespace cleanup, the CLIP word regex (`\p{L}`/`\p{N}` classes),
rank-priority greedy merging with the `</w>` end-of-word marker, and the fixed
77-token context (SOT … EOT … zero padding). Rationale for not adopting
Microsoft.ML.Tokenizers' ClipTokenizer: one fewer runtime dependency, full control over
edge-case behavior, and the algorithm is small enough to own and test exhaustively.
Revisit if real-pack integration reveals subtle divergences.

Verified by synthetic-vocabulary tests (merge priority, marker handling, padding
layout, cleanup) plus a reversible 256-entry byte-encoder test — no model required.

### Image leg: exact-size preprocessing, always resize
Decode read-only via Magick.NET → auto-orient → shortest-edge cover-resize to 224² with
center crop → per-channel CLIP normalization (documented constants in code). The spike
tests caught a real bug here: a "never upscale" guard left small sources at their native
size, which both crashed the tensor writer and would have been wrong anyway — CLIP
requires exactly 224² input, so upscaling small thumbnails is mandatory. Constant-image
plane-mean assertions pin the normalization math.

### Failure model: unavailable ≠ broken
`IImageTextEmbedder.Describe()` reports availability facts without loading anything;
embedding calls on an absent/corrupt pack return per-call error results — never throw,
never crash, never touch the network. Diagnostics surfaces this as "AI model: Not
available — <reason>" plus the expected models directory, so setup problems are visible
without reading logs.

### Conditional integration tests instead of bundled fixtures
`[OnnxModelFact]` (a FactAttribute subclass setting Skip at discovery time) runs two
end-to-end tests only when a complete pack exists in a well-known location or
`PICTURE_ORGANIZER_MODELS_DIR`: identical content at different sizes must embed with
cosine > 0.99, different content must score lower than identical content, text must
produce finite 512-dimensional vectors. Without a pack they skip silently — zero noise,
zero extra packages.

## Spike findings / current status

- Dependency restores and builds clean under central package management; Debug/Release
  warning-free with TreatWarningsAsErrors.
- All mechanism tests pass without any model present (synthetic vocabulary, math,
  preprocessing, degradation).
- **Latency numbers are pending a real pack**: install per the setup section, then run
  `dotnet test tests/PictureOrganizer.Infrastructure.Tests -c Release --filter
  OnnxClipEmbedderIntegrationTests` and record image/text latencies from the output
  into this ADR before Milestone 11 begins bulk indexing work.

## Setup: installing a model pack (developer machine)

1. Obtain an open_clip ViT-B/32 export with separate image/text encoders producing
   projected embeddings (not transformer states), e.g. the well-known HuggingFace
   ONNX conversions; verify the model card's license permits local personal use.
2. Create `%LOCALAPPDATA%\PictureOrganizer\models\clip-vit-b32-onnx\`.
3. Copy the export's `model.onnx`, `vocab.json`, `merges.txt` into it (exact names).
   If the export splits encoders into two .onnx files, merge them or use the combined
   variant — the embedder expects one session with both inputs (pixel_values NCHW
   float, input_ids int64 [1×77]).
4. Launch the app → Diagnostics shows "CLIP ViT-B/32 (ONNX) · 512-dimensional
   embeddings"; run the conditional tests to validate accuracy sanity and latency.

## Consequences
- Milestone 11 can proceed against a stable, tested contract (`IImageTextEmbedder`,
  `EmbeddingVector.CosineSimilarity`) regardless of whether a pack is installed.
- The catalog schema (embedding table, dimension column, versioning) remains a
  Milestone 11 decision — deliberately untouched during the spike.

## Revisit conditions
- Real-pack divergence in tokenization → switch to reference vectors comparison or adopt
  Microsoft.ML.Tokenizers behind the same interface.
- DirectML/GPU evaluation → same session API, separate benchmark numbers recorded here.
- Model upgrade (e.g., SigLIP, larger ViT) → new pack folder name + embedding version
  column bump; old vectors recompute lazily, mirroring the perceptual-hash pattern.
