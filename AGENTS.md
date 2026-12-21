# Agent instructions

Product: **DG Database Migration Tool** — `dg-migrate`, distributed as the Docker image `ghcr.io/devmonklabs/dg-migrate`. Read `README.md`, then
`docs/architecture.md`.

## Rules

- Keep it small: SQL-first, forward-only, PostgreSQL first. Out of scope: other providers, undo/repeatable migrations,
  GUI, public library API, plugin loading, CQRS/MediatR/EF Core/generic repositories.
- Dependency direction: Core ← Infrastructure, PostgreSql ← Cli. Core must not reference Npgsql, the file system layer or the CLI
  (`ArchitectureTests` enforce it). No Npgsql types in Core signatures.
- Safety invariants (do not weaken): the lock, history reads and migration SQL share one session; plan only after the lock;
  each migration + history row in one transaction; read-only commands never write; history rows are never edited or deleted;
  a script that was run by hand is recorded only after every effect is verified; drift repair never drops or truncates anything;
  connection strings/credentials never printed, logged or written to files.
- Checksum algorithm and `db_migrations` schema are frozen for compatibility (see `MigrationChecksum`, `PostgreSqlHistoryStore`).
- Rules live in one place: file rules in `MigrationValidator`, state rules in `MigrationPlanner`, exit codes in `ExitCodes`.
- Central package management and the single `VersionPrefix` in `Directory.Build.props`; no per-project versions.

## Commands

```bash
dotnet build DG.DbMigrate.slnx
dotnet test  DG.DbMigrate.slnx        # integration tests need Docker
docker build -t dg-migrate:local .
```

Never publish packages, push tags, or run destructive tests against shared databases without explicit authorization.
