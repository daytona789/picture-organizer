# Distribution and Deployment Guide

Picture Organizer is distributed as an offline-first, portable Windows application. It requires no installation wizard, no administrative privileges, no database servers, and no internet access.

## Distribution Flavors

| Distribution | Size | Description | Requirements |
|---|---|---|---|
| **Standalone (`win-x64-standalone.zip`)** | ~180 MB | Complete self-contained package. ReadyToRun precompiled for instant startup. | Windows 10/11 x64 (Build 19041+). Zero prerequisites. |
| **Framework-Dependent (`win-x64-portable.zip`)** | ~42 MB | Lightweight portable bundle. | .NET 10 Desktop Runtime (x64) installed. |

## Quick Start

1. Download and extract `PictureOrganizer-v1.0-win-x64-standalone.zip` to any folder (e.g. `C:\Tools\PictureOrganizer`).
2. Run `PictureOrganizer.App.exe`.
3. In **Library**, click **Add Library Folder** to choose one or more existing photograph directories.
4. Browse your gallery, search, and organize!

## Data Locations

All application state is kept cleanly separated from your original pictures:
- **Catalog Database:** `%LOCALAPPDATA%\PictureOrganizer\data\catalog.db`
- **Thumbnail Cache:** `%LOCALAPPDATA%\PictureOrganizer\cache\thumbnails\`
- **Application Logs:** `%LOCALAPPDATA%\PictureOrganizer\logs\`
- **Database Backups:** `%LOCALAPPDATA%\PictureOrganizer\backups\`
- **Metadata Exports:** `%LOCALAPPDATA%\PictureOrganizer\exports\`
- **AI Models:** `%LOCALAPPDATA%\PictureOrganizer\models\`

Your original photograph files remain in their original folders and are **never** altered, moved, or deleted.

## Optional Offline AI Models

Picture Organizer runs all core features (scanning, gallery, metadata, timeline, albums, tags, duplicates, FTS5 search) without any additional downloads.

To enable optional on-device AI features:
1. **Semantic Natural-Language Search:** Place CLIP ONNX model files in `%LOCALAPPDATA%\PictureOrganizer\models\clip\`.
2. **Face Recognition & Grouping:** Place YuNet face detector (`face_detection_yunet_2023mar.onnx`) and SFace face recognizer (`face_recognition_sface_2021dec.onnx`) in `%LOCALAPPDATA%\PictureOrganizer\models\face\`.
3. **Offline OCR Text Extraction:** Place PP-OCR detection (`ch_PP-OCRv4_det_infer.onnx`), recognition (`ch_PP-OCRv4_rec_infer.onnx`), and character dictionary (`ppocr_keys_v1.txt`) in `%LOCALAPPDATA%\PictureOrganizer\models\ocr\`.
4. **Local Vision Assistant (Captions & Tags):** Run [LM Studio](https://lmstudio.ai/) on localhost (`http://127.0.0.1:1234`) with any vision-capable GGUF model.

## Packaging from Source

To build and package releases locally:
```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Configuration Release -Version 1.0.0
```
Outputs and SHA-256 checksums are generated in `artifacts\dist\`.
