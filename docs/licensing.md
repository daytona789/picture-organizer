# Licensing

## Project license

Proprietary, private project. All rights reserved. No distribution grant is implied.
If the project is ever distributed, choose and document a real license first.

## Third-party components (current)

| Component | License | Notes |
|---|---|---|
| .NET 10 runtime/SDK | MIT | |
| CommunityToolkit.Mvvm 8.4.2 | MIT | Microsoft/.NET Foundation maintained |
| Microsoft.Extensions.* 10.0.11 | MIT | DI + Logging |
| xUnit 2.9.3 / runner 2.8.2 / Test SDK 18.9.0 | MIT | Test infrastructure |
| Microsoft.Data.Sqlite 10.0.11 | MIT (SQLitePCLRaw Apache 2.0) | Embedded catalog database; ADR 0006 |
| MetadataExtractor 2.9.3 | Apache 2.0 | EXIF/XMP/GPS metadata reading; ADR 0009 |
| Magick.NET-Q8-AnyCPU 14.16.0 | Apache 2.0 / ImageMagick license | Image decode + thumbnail rendering; ADR 0009. HEIC/HEIF read-only in current builds (write disabled by licensing); re-verify per exact version |
| Microsoft.ML.OnnxRuntime.DirectML 1.22.0 | MIT | Local DirectML GPU + CPU fallback inference for semantic-search embeddings, face detection/recognition, and OCR; adopted Milestone 10 (ADR 0016) and upgraded to DirectML in Milestone 31 (ADR 0038). No model weights are bundled or downloaded by the app |
| OpenCV Zoo **YuNet** ONNX weights | Apache 2.0 | Face detection for the face-grouping spike; ADR 0020. User-installed model pack `face-yunet-sface-onnx`; never bundled or downloaded by the app |
| OpenCV Zoo **SFace** ONNX weights | Apache 2.0 | Face embeddings (128-d) for the face-grouping spike; ADR 0020. User-installed pack, same rules as YuNet |

> Rejected for licensing: InsightFace `buffalo_l` (RetinaFace/ArcFace) — weights are
> distributed for non-commercial research only, which conflicts with general local use.
> Code being MIT does not clean up the weight license.

## Planned third-party components (verify again at adoption time)

- CLIP ViT-B/32 ONNX model weights (per-model license — record exact repository, file,
  hashes, and terms in ADR 0016 before any distribution beyond the developer machine).


- LM Studio: free for personal use; commercial/workplace use requires LM Studio's own
  business license. Not redistributable with the organizer. If the app is ever shared,
  users install their own copy and accept its terms.
- AI model weights carry licenses separate from their code repositories; every adopted model
  gets a decision record covering the exact repository, quantization file, hashes, and terms.
  Vision GGUF models used through LM Studio (Milestone 12 spike) are chosen, downloaded,
  and licensed entirely by the user — the organizer never bundles or fetches them.
