# Optional local vision AI (LM Studio) — constitution

The application may integrate LM Studio as an optional local vision-language assistant for
rich enrichment. It is never a mandatory dependency: the app stays fully functional when
LM Studio is absent, stopped, model-less, failing, timing out, or on machines without a GPU.

## Three levels of intelligence

1. **Deterministic C#** — scanning, metadata, thumbnails, hashes, missing-file detection.
2. **ONNX Runtime embeddings** — efficient full-library semantic indexing and search.
3. **Optional LM Studio VLM** — captions, tag suggestions, classification, visible-text hints,
   questions about explicitly selected photos, small user-chosen batches.

LM Studio must not provide filesystem scanning, metadata extraction, thumbnails, duplicate
detection, primary similarity/search indexing, database ownership, SQL/shell execution,
file mutation, automatic tag approval, or person identification.

## Integration rules

- C# `HttpClient` against the local REST API (`http://127.0.0.1:1234` default). Loopback only;
  optional bearer token via Windows-protected storage; no LAN serving; no MCP/tools.
- Core defines `ILocalVisionAssistant` and request/result types; Infrastructure hosts the
  LmStudio client implementation. Core never knows ports, REST payloads, or GGUF details.
- Strict versioned JSON responses (`response_format: json_schema` where available) validated
  against a fixed schema; malformed responses are recorded failures; max one retry; one image
  per request; one request at a time; stateless per-image context.
- Generated tags are stored as suggestions (`Pending → Accepted/Rejected/Edited`) and never
  written directly into the approved tag catalog.

## Image preparation

Never send originals. Build a temporary analysis preview: JPEG, orientation corrected, sRGB,
long edge ≤1280 px (2048 px document profile only), quality ~85, EXIF/GPS/XMP stripped,
deleted after use.

## Hardware policy (dev machine)

RTX A500 Laptop 4 GB VRAM: prefer 2B–4B Q4_K_M models, context ≤4096 tokens, partial offload
allowed, CPU fallback mandatory. Force the NVIDIA GPU in Windows graphics settings during
benchmarking; also measure a CPU-only baseline (narrow memory bus may make gains modest).

Model selection is comparative at spike time from the current LM Studio catalog (the original
Qwen2.5-VL-3B recommendation predates newer generations); verify exact repo + quantization
license before use. Never bundle models with the organizer.

## Milestone 12 spike acceptance criteria

App starts without LM Studio; server detection works; vision-capable models listed; explicit
model selection required; one stripped preview analyzed; strict JSON enforced; invalid
responses rejected safely; cancellation works; timeouts do not freeze the UI; suggestions not
auto-approved; nothing beyond loopback; latency/RAM/VRAM/quality recorded; licenses documented;
spike stops before bulk processing.

## Throughput expectations

At ~5 s/photo: 1k ≈ 1.4 h, 10k ≈ 13.9 h, 100k ≈ 5.8 days. Suitable for selected photos,
albums, recent imports, and overnight queues — never full-library bulk indexing. Bulk work
belongs to Level 2 embeddings.

## Enabling the assistant (Milestone 12 spike; UI selection added in Milestone 13)

**Preferred path (no hand-editing):** start LM Studio with its local server enabled and
load a vision-capable model, then in the Gallery details panel press *Describe with AI*.
The app lists the server's loaded models in a dropdown — pick one and press *Use*.
The choice is saved to `vision.json` automatically and takes effect immediately
(`ILocalVisionAssistant.SelectModel`).

Hand-editing `vision.json` still works. The client reads it from the data directory
(`%LOCALAPPDATA%\PictureOrganizer\Development\vision.json` for dev builds):

```json
{
  "endpoint": "http://127.0.0.1:1234",
  "modelId": "qwen2.5-vl-3b-instruct",
  "requestTimeoutSeconds": 120
}
```

Note the app rewrites exactly these four fields when a model is chosen from the UI;
unknown hand-edited fields are not preserved. Without any selection (or without the
server) every other feature is unaffected.

## Benchmark record (fill in during manual verification)

| Model / quant | GPU offload | Latency per preview | RAM peak | VRAM peak | Caption quality |
|---|---|---|---|---|---|
| _pending manual run_ | | | | | |

Measure with Task Manager / `nvidia-smi -l 1` while running a real analysis through the
integration test (`LmStudioVisionIntegrationTests`, requires server + vision.json).

## Batch background AI vision tagging (Milestone 24, ADR 0030)

Bulk vision processing is integrated into the durable SQLite-backed job queue (`IScanJobService`):
- Users trigger batch runs per library via the *AI Vision Tagging* button on the Library page.
- The single-consumer background worker processes candidates sequentially (one at a time, loopback only).
- Candidates are filtered: only `Present` photos with supported image formats are checked.
- Photos that already have suggestions in `vision_suggestion` are counted as reused and skipped, ensuring the job is safe to resume across restarts.
- Suggestions remain strictly advisory (`Pending`); original photographs are never modified.
- Users can review suggested tags and captions in the Gallery details panel individually or in bulk using the *Accept all* / *Dismiss all* buttons.

## Milestone 14 face-grouping spike (ADR 0020)

Models: **YuNet** (detection) + **SFace** (128-d embeddings), both Apache-2.0 from
OpenCV Zoo — chosen over InsightFace `buffalo_l` whose weights are non-commercial.
The user installs the pack manually into `{models}\face-yunet-sface-onnx\`
(`yunet.onnx` + `sface.onnx`, files from the opencv_zoo ONNX exports); the app never
downloads or bundles them. Detection runs on a ≤640 px copy; embeddings come from
full-resolution 5-point-aligned 112×112 crops; grouping uses cosine ≥ 0.363 with
transitive chaining (Core `FaceClusterer`).

Spike acceptance criteria: pack absent → Diagnostics shows setup guidance, nothing
else changes; pack present → conditional integration test runs detection+embedding
end to end without throwing and records latency; geometry (IoU, similarity warp) is
unit-tested model-free; no DB schema, no gallery UI, no automatic library clustering —
quality is reviewed on real photos before any production surface.

### Face benchmark record (fill in during manual verification)

| Image | Faces found | Latency | RAM peak | Notes |
|---|---|---|---|---|
| _pending manual run_ | | | | |
