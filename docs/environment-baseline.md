# Environment baseline

Verified facts about the development machine. Re-verify before retargeting or scaffolding.
Last verified: 2026-11-12.

## .NET SDKs

```
dotnet --list-sdks
9.0.321 [C:\Program Files\dotnet\sdk]
10.0.404 [C:\Program Files\dotnet\sdk]
```

## Desktop runtimes

```
Microsoft.WindowsDesktop.App 8.0.34
Microsoft.WindowsDesktop.App 9.0.23
Microsoft.WindowsDesktop.App 10.0.15
```

## Visual Studio instances (vswhere)

| Edition | Version | Path | Workloads |
|---|---|---|---|
| Visual Studio Community 2022 | 17.14.37906.3 | `C:\Program Files\Microsoft Visual Studio\2022\Community` | CoreEditor, NetWeb |
| Visual Studio Community 2026 | 18.11.12402.416 | `C:\Program Files\Microsoft Visual Studio\18\Community` | CoreEditor, NetWeb |

**Resolved 2026-08-24:** the `.NET desktop development` workload was installed and the full
manual F5 acceptance procedure passed (solution opens, Debug|x64, startup project correct,
navigation works, Diagnostics values shown, 23/23 tests in Test Explorer *at that time*, logs
written under the development data directory).

## Target framework decision

- Project targets `net10.0-windows` (.NET 10 LTS, supported until 2028-11-14).
- `global.json` pins SDK feature band `10.0.4xx` with `rollForward: latestFeature`.
- Historical note: the original brief targeted net9.0 for VS 2022 compatibility. Live Microsoft
  policy (verified 2026-08-24) shows .NET 9 STS support ends 2026-11-10, making it unsuitable
  for a new project; see `docs/decisions/0003-vs2026-net10-lts.md`.

## Hardware context (relevant to later AI milestones)

- CPU: Intel Core Ultra 7 155H
- RAM: 32 GB
- GPU: NVIDIA RTX A500 Laptop, 4 GB VRAM
- LM Studio installed; server default port 1234 observed running. No vision-capable model
  downloaded yet.

## Validation snapshot (milestones 39–48, 2026-11-13; re-validated 2026-11-27)

Run from `C:\Personal\picture-orginazer`:

- `dotnet restore PictureOrganizer.sln` — up to date.
- `dotnet format PictureOrganizer.sln --verify-no-changes` — clean.
- `dotnet build PictureOrganizer.sln -c Debug` — 0 warnings, 0 errors.
- `dotnet test PictureOrganizer.sln -c Debug` — 702 passed, 4 skipped (optional
  LM Studio/ONNX model integrations): Core 138, App 226, Infrastructure 338.
- `dotnet build PictureOrganizer.sln -c Release` — 0 warnings, 0 errors.

Visual Studio F5 was **not** re-run for these milestones; the IDE acceptance procedure from
2026-08-24 above remains the last hands-on verification.
