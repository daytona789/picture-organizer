# Dependency policy

Before adding any dependency, answer all of these in the milestone report and record an ADR:

1. Why it is needed; why the standard library is insufficient.
2. Why existing dependencies are insufficient.
3. License; personal/commercial use terms; redistribution; attribution.
4. Native binaries included? Installer-size impact?
5. Maintenance activity and security considerations.
6. Is it required for the **current** milestone?

## Mechanics

- Central package management via `Directory.Packages.props`; exact versions pinned.
- Sources restricted to nuget.org via `NuGet.config`.
- No dependencies for unimplemented future features.

## Current third-party dependencies

| Package | Version | License | Used for |
|---|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | MIT | ObservableObject, RelayCommand, source generators |
| Microsoft.Extensions.DependencyInjection | 10.0.11 | MIT | Composition root |
| Microsoft.Extensions.Logging | 10.0.11 | MIT | Logging abstractions + factory |
| Microsoft.Extensions.Logging.Abstractions | 10.0.11 | MIT | ILogger in Infrastructure |
| Microsoft.NET.Test.Sdk / xunit / xunit.runner.visualstudio | see props | MIT | Test projects |
| Microsoft.Data.Sqlite | 10.0.11 | MIT (SQLitePCLRaw Apache 2.0) | Embedded catalog database; ADR 0006 |
| MetadataExtractor | 2.9.3 | Apache 2.0 | EXIF/XMP/GPS reading; ADR 0009 |
| Magick.NET-Q8-AnyCPU | 14.16.0 | Apache 2.0 (ImageMagick license) | Image decode + thumbnail rendering; ADR 0009 |
| Microsoft.ML.OnnxRuntime.DirectML | 1.22.0 | MIT | Local DirectML GPU + CPU fallback inference for CLIP, YuNet/SFace, and PP-OCR; ADR 0016, ADR 0038 |

Planned (not yet added): nothing.
Each is added only in its own milestone.
