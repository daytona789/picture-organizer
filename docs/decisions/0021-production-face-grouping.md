# ADR 0021: Production face grouping and People workflow

Date: 2026-09-01
Status: Accepted
Milestone: 15

## Context

Milestone 14 proved the face detection and embedding pipeline using OpenCV Zoo's Apache-2.0 YuNet + SFace models (ADR 0020).
This milestone turns that spike into a fully offline product feature: persisting detected face bounding boxes and embeddings, incrementally indexing photos, clustering embeddings into person groups with `FaceClusterer`, and providing a dedicated **People** navigation page in WPF.

## Decision

### Storage: `detected_face`, `face_embedding`, `person`, `person_face` (migration 0012)

- **`detected_face`**: Bounding box coordinates (`x`, `y`, `width`, `height`), `detection_score`, timestamps, and staleness stamps (`source_file_size_bytes`, `source_last_write_time_utc`) referencing `media_item(id)` ON DELETE CASCADE.
- **`face_embedding`**: 128-d float vector (512-byte little-endian float32 BLOB) and `algo_version` ("sface-128-v1") referencing `detected_face(id)` ON DELETE CASCADE.
- **`person`**: Person entity with `id`, `name` (NOCASE), and `created_at_utc`.
- **`person_face`**: Many-to-one assignment linking `person_id` and `face_id` (composite PK, FKs CASCADE).

### Indexing and Clustering Workflow

1. **Incremental Face Indexing (`IFaceIndexer`)**:
   - Sweeps Present processable photos; photos with matching file size, last-write time, and `sface-128-v1` embeddings are reused instantly.
   - For photos lacking fresh detections, `IFaceAnalyzer.AnalyzeAsync` extracts bounding boxes and 128-d unit-length embeddings in a single read-only pass.
   - If the model pack (`face-yunet-sface-onnx`) is missing, indexing reports a clear explanation without throwing.

2. **Clustering Strategy**:
   - Unassigned faces are first compared against existing person clusters (using maximum cosine similarity). If similarity exceeds the threshold (0.363), the face is automatically linked to the best-matching person.
   - Remaining unassigned faces are clustered using `FaceClusterer.Cluster(...)` with transitive union-find chaining. Each resulting cluster creates a new `Person` ("Person 1", "Person 2", ...) and assigns its member faces.

3. **Human Control and Privacy**:
   - All inference and biometrics stay 100% offline and local on the machine.
   - Original photos are never modified, renamed, or moved.
   - Users can rename persons, delete person records (which unassigns faces without touching files), and merge person clusters.

### UX Surface: People Page

- Top toolbar with "Scan & Group Faces", live progress bar via `MarshaledProgress<FaceIndexProgress>`, and cancel support.
- Guidance banner displayed when face model packs are not yet installed.
- Left-hand list of recognized people displaying avatar thumbnail crops, person names, photo counts, and face counts.
- Add Person, Inline Rename (with Enter/Escape handling), and Delete controls.
- Right-hand paged virtualized gallery of all photos containing the selected person, reusing the standard gallery tile and detail projection.

## Consequences

- Biometric face embeddings are stored purely as regenerable cache data. Deleting the catalog or a photo leaves original photos completely intact.
- Missing model pack fails soft with helpful setup guidance in the UI and Diagnostics.
- Transitive clustering groups visually similar faces reliably while allowing users full control to refine, rename, and merge clusters.
