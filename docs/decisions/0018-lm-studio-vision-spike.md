# ADR 0018: LM Studio vision-enrichment spike

## Context
Level-3 of the AI constitution (docs/local-ai.md): an optional local vision-language
model for captions and tag suggestions on explicitly analyzed pictures. Milestone 12 is a
technical spike — prove the integration end to end and stop before any bulk processing.
The app must remain fully functional with LM Studio absent, stopped, or model-less.

## Decision

### Contract lives in Core; LM Studio details live in Infrastructure
`ILocalVisionAssistant` (Core) exposes exactly two operations: `Describe()` — cheap,
repeatable server/model facts — and `AnalyzeImageAsync(path)` — one picture in, caption +
advisory tags out. Result objects everywhere; no exception ever escapes the seam for an
unavailable server or invalid reply. Core knows nothing of ports, REST payloads, or GGUF.

### Loopback only, enforced twice
The client validates the configured endpoint is 127.0.0.1 / ::1 / localhost before every
call and refuses non-loopback targets without touching the network; redirects are disabled
so a loopback request cannot be bounced elsewhere. No bearer token yet (spike); Windows-
protected storage noted as the future mechanism.

### Explicit model selection via vision.json
LM Studio reports loaded models but not their capabilities, so the spike requires the user
to name the model: `%LOCALAPPDATA%\PictureOrganizer[ \Development]\vision.json`:

```json
{ "endpoint": "http://127.0.0.1:1234", "modelId": "qwen2.5-vl-3b-instruct" }
```

Missing/broken file → defaults → assistant unavailable with guidance; nothing else changes.

### One stripped preview per request
The original file is opened strictly read-only; analysis runs on an in-memory JPEG preview
(auto-oriented, sRGB, long edge ≤1280 px, quality 85, EXIF/GPS/XMP stripped via Magick
Strip after orienting). Nothing is written next to originals; no temp files persist.

### Strict JSON enforced twice, one retry budget
Requests ask for `response_format: json_schema` (caption required, ≤12 tags); replies are
parsed defensively regardless (code fences/prose tolerated by extracting the first balanced
JSON object, wrong types skipped, tags capped/deduped). A non-JSON reply is a recorded
failure, never a crash. Transport faults get at most one retry; malformed content does not
(retrying identical input wastes time).

### Diagnostics surface
Diagnostics page gains a "Vision assistant" entry: endpoint, selected model, loaded-model
count when available; detection guidance ("start LM Studio…"), selection guidance listing
loaded models, or refusal reason otherwise.

## Findings from the spike build
- Wire protocol verified offline against an in-process TCP stand-in (loopback): models
  list, chat completion, base64 `data:image/jpeg` image part, strict-JSON replies.
- `JsonContent.Create(anonymous)` sends **chunked** request bodies (`Transfer-Encoding:
  chunked`) — several local servers dislike it; the client therefore serializes up-front
  and sends a definite Content-Length.
- Latency/RAM/VRAM/quality numbers are recorded manually with a real model pack (see
  "Benchmark record" in docs/local-ai.md) — they depend on the chosen model/quantization.

## Consequences
- Suggestions are advisory only; M13 will store them as Pending suggestions requiring
  explicit human approval — never auto-written into the approved catalog.
- Spike stops here by design: no background queue, no batch UI, no automatic enrichment.
- Revisit when enabling batches: sequential requests only (local VRAM), cancellation
  between pictures, resumable progress, per-picture failure isolation.
