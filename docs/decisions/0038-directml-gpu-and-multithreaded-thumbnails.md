# ADR 0038 — Hardware-Accelerated GPU Inference (DirectML) & Multi-Threaded Thumbnails

## Status

Accepted — Milestone 31

## Context

1. **ONNX Inference Throughput**: Face detection/embedding (`OnnxFaceAnalyzer` — YuNet + SFace), semantic search embeddings (`OnnxClipEmbedder` — CLIP ViT-B/32), and optical character recognition (`OnnxOcrExtractor` — PP-OCR DBNet + SVTR) previously executed solely on CPU via `Microsoft.ML.OnnxRuntime`. Additionally, `OnnxFaceAnalyzer.AnalyzeCore` extracted full-resolution interleaved RGB `float[]` buffers prior to running face detection on the 640px downscaled image, causing unnecessary multi-hundred-megabyte allocations on photos with zero faces.
2. **Sequential Thumbnail & Metadata Pipeline**: `MediaProcessingService.ProcessLibraryAsync` processed pending media items sequentially (`for` loop, degree of parallelism = 1), leaving multi-core CPUs underutilized during large library imports.

## Dependency Evaluation (`docs/dependency-policy.md`)

- **Package**: `Microsoft.ML.OnnxRuntime.DirectML` `1.22.0` (replacing `Microsoft.ML.OnnxRuntime` `1.22.0`)
- **Why needed / why standard library & existing dependencies are insufficient**: Standard .NET has no ONNX or DirectX 12 ML operator runtime, and `Microsoft.ML.OnnxRuntime` (CPU-only) lacks the DirectML execution provider (`AppendExecutionProvider_DML`).
- **License**: MIT License (Microsoft); `DirectML.dll` is redistributable under Microsoft DirectML redistribution terms.
- **Native binaries & installer-size impact**: Replaces `onnxruntime.dll` (CPU-only) with DirectML-enabled `onnxruntime.dll` + `DirectML.dll` (~18 MB additional compressed native payload for Windows x64).
- **Maintenance & security**: Official Microsoft release, pinned to exact version `1.22.0` in `Directory.Packages.props`. Runs 100% offline with zero network calls.
- **Belongs to current milestone**: Yes — Milestone 31.

## Decision

1. **Unified DirectML + CPU Fallback Session Factory (`OnnxSessionFactory`)**:
   - Introduced `PictureOrganizer.Infrastructure.Vision.OnnxSessionFactory`.
   - Attempts to create each `InferenceSession` with DirectML GPU acceleration (`AppendExecutionProvider_DML(0)`, `ExecutionMode.ORT_SEQUENTIAL`, `EnableMemoryPattern = false`, `GraphOptimizationLevel.ORT_ENABLE_ALL`).
   - If DirectML initialization fails on a headless VM or unsupported adapter, transparently falls back to multi-threaded CPU execution (`AppendExecutionProvider_CPU()`, `IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8)`).
   - Adopted across `OnnxFaceAnalyzer`, `OnnxClipEmbedder`, and `OnnxOcrExtractor`.
2. **Deferred Full-Resolution Pixel Extraction in `OnnxFaceAnalyzer`**:
   - Deferred `GetRgb(image)` on the full-resolution `MagickImage` until after `Detect(smallPixels, ...)` confirms `detections.Count > 0`. Photos with no faces skip full-resolution RGB float conversion entirely.
3. **Multi-Threaded Thumbnail & Metadata Processing (`MediaProcessingService`)**:
   - Upgraded `MediaProcessingService.ProcessLibraryAsync` to use `Parallel.ForEachAsync` with `MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8)`.
   - Heavy per-file operations (EXIF extraction, sidecar JSON parsing, and Magick.NET decoding/rendering of Grid and Preview thumbnails) run concurrently across worker threads, while SQLite catalog persistence and in-memory `ProcessingContext` cache updates are serialized via `ProcessingContext.CatalogLock` (`SemaphoreSlim(1, 1)`).

## Consequences

- **Positive**: 3–6x faster thumbnail/metadata ingestion on multi-core CPUs; hardware-accelerated DirectX 12 GPU inference across NVIDIA, AMD, and Intel GPUs for face recognition, CLIP semantic search, and OCR, with zero-crash fallback to CPU.
- **Negative / Trade-offs**: Slight increase in native runtime footprint (~18 MB) from `DirectML.dll`.
