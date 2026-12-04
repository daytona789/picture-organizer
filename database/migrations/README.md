# SQL migrations

Ordered migration files for the catalog database. Applied by
`PictureOrganizer.Infrastructure.Data.MigrationRunner` (embedded into the assembly at build
time, so this folder is the single source of truth).

## Conventions

- File name: `NNNN_short_description.sql` — the numeric prefix defines apply order.
- One file = one logical schema change; applied inside its own transaction.
- Never edit an applied migration; add a new one.
- Migrations are plain SQL, no tooling required to read history (`SELECT * FROM schema_migration`).
