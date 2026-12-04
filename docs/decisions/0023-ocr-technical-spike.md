# ADR 0023: Local OCR Technical Spike (Milestone 17)

Date: 2026-09-11
Status: Accepted
Milestone: 17

## Context

A core capability described in `docs/product-requirements.md` is full-text photo search covering printed text, signs, labels, receipts, and handwritten notes.
This technical spike introduces and de-risks offline optical character recognition (OCR) using ONNX Runtime CPU before bulk indexing and full-text search integration in Milestone 18.

## Decisions

### 1. Models & License Gate: PP-OCR (Apache-2.0)

- **Models**:
  - `det.onnx`: DBNet text detection model (~4.7 MB).
  - `rec.onnx`: SVTR / CRNN text recognition model (~10 MB).
  - `keys.txt`: Character vocabulary mapping.
- **License**: Apache-2.0 (OpenCV Zoo / PaddleOCR).
- **Execution**: `Microsoft.ML.OnnxRuntime` CPU execution provider.

### 2. Model Pack Layout

Expected layout under `%LOCALAPPDATA%\PictureOrganizer\{Development\}models\`:

```
ocr-ppocr-onnx/
    det.onnx      (DBNet text detector)
    rec.onnx      (SVTR/CRNN text recognizer)
    keys.txt      (character dictionary)
```

The application never downloads models over the network. If the folder or files are missing, `IOcrExtractor.Describe()` reports unavailable status cleanly.

### 3. Pure C# CTC Decoder

A dedicated Connectionist Temporal Classification (`CtcDecoder`) greedy decoder was implemented in `PictureOrganizer.Core.Ocr`:
- Argmax token prediction per time sequence step.
- Consecutive duplicate token collapse and CTC blank token stripping.
- Character mapping via `keys.txt` vocabulary and confidence score aggregation.

### 4. Image Preprocessing & Region Extraction

- **Detection**: Image read read-only via `Magick.NET` with `AutoOrient = true` -> scaled to multiple of 32 (capped at 960px) -> ImageNet normalized RGB tensor -> DBNet inference -> connected component BFS box extraction -> 1.2x bounding box unclip expansion.
- **Recognition**: Region crop from original image -> scaled to 48px height -> normalized RGB tensor -> recognition inference -> `CtcDecoder` -> filtered by minimum confidence.

## Consequences

- Milestone 18 can proceed with SQLite OCR table migrations, background OCR job indexing, and FTS5 search integration against the tested `IOcrExtractor` abstraction.
- Zero extra native DLL dependencies added to the project.
