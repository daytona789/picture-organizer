# ADR 0020: Face-grouping spike (YuNet + SFace)

Date: 2026-08-25
Status: Accepted
Milestone: 14

## Context

The roadmap gates the face-grouping spike behind an explicit model-license decision.
The default-quality choice in this space — InsightFace's `buffalo_l` pack (RetinaFace +
ArcFace) — ships weights under a **non-commercial research-only** clause even though
the code is MIT, which fails the project's licensing bar. The user approved the
Apache-2.0 alternative from OpenCV Zoo.

## Decision

### Models: YuNet + SFace, both Apache-2.0

- **YuNet** (`yunet.onnx`, ~230 KB): single-shot face detector returning boxes plus
  five landmarks (eyes, nose tip, mouth corners).
- **SFace** (`sface.onnx`, ~37 MB): 128-d face embedding from a landmark-aligned
  112×112 crop; OpenCV Zoo reference cosine similarity threshold 0.363.

Same pack discipline as CLIP (ADR 0016): a `face-yunet-sface-onnx` folder under the
application models directory, installed manually by the user, never downloaded or
bundled by the app. Missing/broken packs degrade to unavailable-info and per-call
error results — never exceptions, never network access, CPU execution provider only.

### Pipeline

1. Decode the original read-only (Magick), auto-orient, strip all metadata.
2. Detect on a downscaled copy capped at 640 px long edge: BGR blob minus the YuNet
   means (104/117/123), anchor decode over strides 8/16/32 with two anchors per cell,
   sigmoid scores, threshold 0.6, IoU-NMS at 0.3.
3. For each detection: least-squares similarity transform mapping its five landmarks
   onto the canonical ArcFace 112×112 template, inverse-mapped bilinear sampling from
   the FULL-resolution image (detection coordinates are scaled back up first).
4. SFace on the aligned crop ((pixel/127.5)−1, RGB-first as in the reference), output
   truncated/validated to 128 dims, L2-normalized.

Grouping is pure Core logic (`FaceClusterer`): pairwise cosine ≥ threshold with
transitive union-find chaining — the same semantics as perceptual similarity (ADR
0014). Default threshold is SFace's reference 0.363; the production milestone decides
the persisted threshold and UX.

### Spike scope (stops here, like M10/M12)

Diagnostics gains a "Face models" entry; `IFaceAnalyzer` exists behind DI; geometry
and decode logic are unit-tested without models; a conditional integration test runs
the full pipeline when the pack is present and records latency. No DB schema, no
gallery UI, no automatic clustering of the library yet — results must be reviewed on
real photos before any production surface exists.

## Consequences

- The license gate is satisfied with documented Apache-2.0 provenance.
- Faces are biometric data: embeddings stay in memory during the spike; when
  persistence arrives it will follow the derived-cache rules (versioned algo id,
  recomputable, never authoritative) and clusters will be local-only with no names
  attached unless a human types them.
- Detection constants (threshold/NMS/max edge) are internal settable fields so the
  benchmark milestone can tune them without re-architecture.
- Known limits: exact preprocessing constants follow the OpenCV Zoo references;
  embedding QUALITY verification requires real photos and belongs to the manual
  benchmark step, exactly as with the VLM spike.

## Revisit when

- Production grouping lands → persistence schema, per-person naming UX, thresholds.
- Accuracy insufficient → swap embedding model behind the same interface (new pack,
  new algo version); consider GPU EP if VRAM budget allows after benchmarks.
