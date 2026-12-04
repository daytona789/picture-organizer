# ADR 0027: Standalone Packaging, Release Distribution, and Performance Profiling

Date: 2026-09-11
Status: Accepted
Milestone: 21

## Context

Picture Organizer is a Windows-only, offline-first photograph cataloging application. To finalize product delivery, the application requires:
1. Seamless standalone distribution for end users without demanding prior .NET runtime, SDK, Python, or database installations.
2. A fast, reliable distribution layout compatible with unmanaged native dependencies (`onnxruntime.dll`, `Magick.Native-Q8-x64.dll`, `e_sqlite3.dll`).
3. Automated release packaging scripts producing reproducible artifacts with cryptographic checksums.
4. Scalability and latency validation ensuring high performance across large photo collections (>10,000 items).
5. Formal verification of offline security, zero cloud telemetry, and bit-for-bit immutability of original photographs.

## Decisions

### 1. Standalone Self-Contained Deployment Strategy

Picture Organizer relies heavily on native, unmanaged C++ binaries:
- ONNX Runtime native engine (`onnxruntime.dll`, `onnxruntime_providers_shared.dll`)
- ImageMagick native engine (`Magick.Native-Q8-x64.dll`)
- SQLite native database engine (`e_sqlite3.dll`)

Packing everything into a single-file executable (`PublishSingleFile=true`) causes Windows to unpack over 140 MB of native DLLs into the user's `%TEMP%` folder on every process launch, inducing significant startup lag and false-positive antivirus heuristic locks.

Therefore, we adopted a portable folder distribution architecture:
- **`win-x64-standalone`**: Fully self-contained .NET 10 LTS runtime bundled with `PublishReadyToRun=true` to eliminate JIT compilation latency on startup. Does not require any external .NET runtime.
- **`win-x64-portable`**: Compact (~42 MB) framework-dependent distribution for systems with .NET 10 Desktop Runtime already installed.

### 2. Automated Release Packaging Script (`scripts/package-release.ps1`)

Automates the complete release lifecycle:
1. Cleans and stages distribution targets.
2. Publishes both standalone and framework-dependent profiles.
3. Bundles documentation (`README.md`, `distribution.md`, `security-and-privacy.md`, `local-ai.md`).
4. Generates standard `.zip` archives.
5. Computes SHA-256 hashes into `SHA256SUMS.txt`.

### 3. Performance & Scalability Benchmarks (`CatalogPerformanceTests`)

Automated benchmarks confirm:
- **Bulk Ingestion**: 10,000 items inserted with indexes and FTS5 synchronization in under 1.5 seconds.
- **Virtualized Paging**: 50-item page queries execute in < 5ms on average across 10,000 items.
- **Large Page Chunks**: 200-item timeline queries execute in < 15ms.
- **FTS5 Search**: Sub-10ms full-text query matching.
- **Catalog Maintenance**: Sub-100ms integrity checks and rapid vacuum operations.

### 4. Offline Security & Privacy Audit (`OfflinePrivacyAuditTests`)

- Confirmed zero telemetry or analytics assemblies in the dependency closure.
- Confirmed loopback enforcement on local AI endpoints (`127.0.0.1` / `localhost`).
- Confirmed bit-for-bit SHA-256 and timestamp immutability of original photograph files before and after scanning.

## Consequences

- End users can download, extract, and double-click `PictureOrganizer.App.exe` immediately.
- Hardware and local CPU resources are maximized via ReadyToRun precompilation.
- Zero data leaves the local machine.
