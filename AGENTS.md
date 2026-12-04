# AGENTS.md — Operating rules for AI coding assistants

You are working on **Picture Organizer**, a Windows-only, privacy-first, offline photo organizer.
Read this file before modifying anything. Read the doc listed for each task before implementing.

## Durable rules

1. **One milestone at a time.** Implement only the explicitly requested milestone, validate,
   report, and stop. The roadmap lives in `docs/roadmap.md`.
2. **Original photographs are sacred.** Scanning is read-only. Never rename, move, rotate,
   rewrite metadata, or delete an original file. "Missing" is not "deleted". No feature ever
   deletes automatically.
3. **No cloud, no paid services, no telemetry.** The application must run fully offline.
   See `docs/security-and-privacy.md`.
4. **Dependency gate.** Before adding any package: state why it is needed, its license,
   installer-size impact, and whether it belongs to the current milestone. Record the decision
   in `docs/decisions/`. Central versions live in `Directory.Packages.props`; pin exact versions.
5. **Verify the environment before scaffolding or retargeting.** Run `dotnet --list-sdks`,
   check installed VS instances with vswhere, record facts in `docs/environment-baseline.md`.
   Never trust stale instructions over the actual machine.
6. **Layer boundaries are enforced by TFMs:** Core targets plain `net10.0` (cannot use WPF),
   Infrastructure targets `net10.0`, App targets `net10.0-windows` with `UseWPF`.
   Views never touch SQL/files/images; ViewModels never touch SQLite/Magick/directories.
7. **Validation before reporting.** Run:
   - `dotnet restore PictureOrganizer.sln`
   - `dotnet format PictureOrganizer.sln --verify-no-changes`
   - `dotnet build PictureOrganizer.sln -c Debug`
   - `dotnet test PictureOrganizer.sln -c Debug`
   - `dotnet build PictureOrganizer.sln -c Release`
8. **Never claim Visual Studio F5 verification unless you actually performed it in the IDE.**
   If unavailable, say so and provide the manual test procedure.
9. **Update documentation** (affected docs + decision records) as part of every milestone.
10. **Report at the end of every milestone:** summary, files created/modified, dependencies +
    licenses, commands executed, build/test results, warnings, known limitations, features NOT
    implemented, recommended next milestone. Then stop.

## Documentation map

- `docs/product-requirements.md` — what we are building and what we refuse to build
- `docs/architecture.md` — layers, dependency flow, MVVM policy, data locations
- `docs/security-and-privacy.md` — data-safety rules, logging rules, security boundaries
- `docs/dependency-policy.md` — how to evaluate and add dependencies
- `docs/testing.md` — test strategy and categories
- `docs/licensing.md` — project license stance and third-party licenses
- `docs/local-ai.md` — optional LM Studio vision-enrichment subsystem (later milestone)
- `docs/environment-baseline.md` — verified development environment facts
- `docs/decisions/` — architecture decision records
