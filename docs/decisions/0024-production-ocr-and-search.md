# ADR 0024: Production OCR Extraction & Full-Text Search Integration

Date: 2026-09-11
Status: Accepted
Milestone: 18

## Context

Milestone 17 verified the offline optical character recognition pipeline using ONNX Runtime CPU and PP-OCRv4 models (ADR 0023).
Milestone 18 operationalizes OCR into a production feature:
1. Catalog schema migration (`0013_ocr.sql`) storing extracted text in `ocr_result` and indexing it with SQLite FTS5 in `ocr_fts`.
2. Catalog repository (`IOcrRepository`, `SqliteOcrRepository`) and incremental library-wide background indexer (`IOcrIndexer`, `SqliteOcrIndexer`).
3. Unified full-text search integration across filenames and photo text (`SqliteSearchQuery`).
4. Details Panel integration in Gallery and Search pages with on-demand text extraction and status guidance.

## Decisions

### 1. Database Schema (`0013_ocr.sql`)

- **`ocr_result`**:
  - `media_item_id INTEGER PRIMARY KEY REFERENCES media_item(id) ON DELETE CASCADE`
  - `full_text TEXT NOT NULL`
  - `line_count INTEGER NOT NULL`
  - `word_count INTEGER NOT NULL`
  - `source_file_size_bytes INTEGER NOT NULL`
  - `source_last_write_time_utc TEXT NOT NULL`
  - `extracted_at_utc TEXT NOT NULL`
- **`ocr_fts` (FTS5 Virtual Table)**:
  - `rowid` matched to `media_item(id)`
  - Full-text tokenization and indexing of `full_text`
  - Automated triggers `ocr_fts_ai`, `ocr_fts_ad`, `ocr_fts_au` keeping the FTS index synchronized with `ocr_result` changes.

### 2. Search Query Integration (`SqliteSearchQuery`)

Keyword searches in the search page now evaluate:
```sql
(m.id IN (SELECT rowid FROM media_fts WHERE media_fts MATCH $match)
 OR m.id IN (SELECT rowid FROM ocr_fts WHERE ocr_fts MATCH $match))
```
This enables unified full-text search: typing keywords (such as store names, product labels, signs, or receipt words) matches photos containing those words without altering filename search behavior or duplicating search results.

### 3. Incremental Indexer (`SqliteOcrIndexer`)

- Scans present media items in each library.
- Compares `source_file_size_bytes` and `source_last_write_time_utc` to avoid redundant OCR extraction passes.
- Read-only processing: original photo files are strictly unopened for writing and never modified.
- Fail-soft behavior: if the PP-OCR model pack is missing, reports clear explanation without throwing.

### 4. Details Panel Integration

- In both `GalleryPage` and `SearchPage`, the details panel contains a dedicated "Text in photo (OCR)" section.
- Displays extracted text with clean formatting.
- Includes an "Extract Text (OCR)" button allowing users to run OCR on-demand on the selected photo.
- Provides informative status guidance when the model pack is missing or when no text is detected.

## Consequences

- Full-text search seamlessly matches words photographed in the real world.
- Original photographs remain sacred: never renamed, moved, or altered.
- All processing is 100% offline, private, and local on CPU.
