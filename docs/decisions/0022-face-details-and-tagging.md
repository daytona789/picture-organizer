# ADR 0022: Face Details and Photo Person Tagging Workflow

Date: 2026-09-01
Status: Accepted
Milestone: 16

## Context

Milestones 14 and 15 introduced offline face detection/embedding (YuNet + SFace) and library-wide face grouping with the dedicated People page.
To complete the person organization workflow, users need the ability to view detected faces for individual photographs, assign or reassign faces to people, remove false positive detections, and trigger single-photo face detection directly from the Gallery and Search details panels.

## Decision

### Details Panel Integration (`PagedTileBrowserViewModelBase`)

- When a photo is selected in the Gallery or Search page, `GetFacesForMediaItemAsync` loads any persisted face detections for that photo onto `DetectedFaces`.
- Available people summaries are loaded onto `AvailablePeople` to populate the person assignment dropdown.
- Each face tag displays the assigned person name or "Unassigned Face".
- Users can reassign a face to an existing person, unassign a face, create a new named person, or delete a false positive detection (`DeleteFaceAsync`).
- Users can trigger on-demand face detection for a single selected photo via "Find faces in photo" (`DetectFacesCommand`), which runs `IFaceAnalyzer.AnalyzeAsync` and persists detected bounding boxes and embeddings.

### Human-in-the-Loop & Privacy Principles

- All face detections and biometrics stay local and offline on the user's machine.
- Original photo files remain read-only.
- Face deletion removes only database rows in `detected_face`, `face_embedding`, and `person_face` — image files are never modified or deleted.

## Consequences

- Direct photo-level face inspection and tagging is accessible immediately alongside standard metadata, tags, and AI captions.
- False positive detections can be easily removed by the user.
- Missing face model packs display clear setup guidance without application crashes or modal errors.
