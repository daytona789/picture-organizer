# ADR 0006: SQLite with explicit parameterized SQL

## Context
The catalog needs an embedded, zero-admin, offline database with strong full-text search
eventually. Entity Framework Core was rejected early (heavy abstraction over a schema we want
to control precisely); Dapper deferred until mapping boilerplate is a measured problem.

## Decision
Use Microsoft.Data.Sqlite 10.0.11 with hand-written parameterized SQL in Infrastructure
repositories. Schema evolves through ordered embedded SQL migrations in `database/migrations/`
applied transactionally by MigrationRunner with a `schema_migration` ledger. PRAGMA profile is
fixed and tested: foreign_keys ON, WAL, synchronous NORMAL, busy_timeout 5000.

Dependency review: MIT license; native e_sqlite3 bundled automatically (SQLitePCLRaw,
Apache 2.0); FTS5 included in the default build (verified claim from vendor docs; re-verify at
the FTS milestone with `SELECT sqlite_compileoption_used('ENABLE_FTS5')`). Installer impact:
~2–3 MB native binary.

## Alternatives considered
EF Core (too much machinery), LiteDB (no FTS maturity), hosted DB server (violates offline rules).

## Consequences
Full control of schema/indexes; SQL lives in reviewable .sql files and repository code;
mapping code is manual but small so far. Concurrency: WAL + serialized writers planned for M3.

## Revisit conditions
If row-mapping burden grows measurably (consider Dapper) or vector search outgrows brute force
(consider sqlite-vec behind the same repository boundary).
