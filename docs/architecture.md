# Architecture

Ports-and-adapters with the dependency arrows pointing at Core.

```text
Cli ───────────► Core ◄──────────── PostgreSql
 │                ▲
 └────────► Infrastructure
```

| Project | Responsibility | May reference |
|---|---|---|
| `DG.DbMigrate.Core` | Models, parsing, checksum, validation, planning, runner, ports (`IMigrationSource`, `IMigrationDatabase`, `IMigrationSession`), exceptions. No Npgsql, no file system. | `Microsoft.Extensions.Logging.Abstractions` only |
| `DG.DbMigrate.Infrastructure` | `dbmigration.json` loading, `FileSystemMigrationSource`. | Core |
| `DG.DbMigrate.PostgreSql` | `PostgreSqlMigrationDatabase`/`Session`, `HistoryStore`, `MigrationExecutor`, `Schema/` (reference database, snapshot, repair, reconcile). | Core, Npgsql |
| `DG.DbMigrate.Cli` | Argument parsing, commands, output, exit codes, composition root (`DependencyInjection.cs`). Packs as the `dg-migrate` tool. | all |

`ArchitectureTests` fails the build if Core references a provider, Infrastructure or the CLI.

## Run sequence (`migrate`)

```text
load config → read + validate files (immutable snapshot with checksums)
→ open session (1 connection) → acquire advisory lock → create history table if needed
→ read history (same connection, after the lock) → plan → blocked? exit 3
→ check drift in already-applied objects (reference database) and repair what is safe
→ for each pending, ascending: BEGIN; run SQL; INSERT history; COMMIT  (objects exist? reconcile, see Schema folder)
→ check drift against the full file set; report extras
→ release lock, close connection
```

`status`, `validate` and `--dry-run` use `GetHistoryAsync` only: no lock, no DDL, a missing table means "empty".

## Decisions

| Decision | Why |
|---|---|
| One `IMigrationSession` = one physical connection carrying lock, history reads and migration transactions | The lock lives on the session; running SQL elsewhere would not be protected. |
| Unpooled connection per run | Closing it ends the backend session, so a lock can never leak into a pool. |
| Lock key = FNV-1a("dbmm:db_migrations") | Deterministic, per database; every runner uses the same key, so concurrent runners exclude each other. |
| Source returns raw scripts; `MigrationValidator.Build` is the only parser/validator | Discovery has no DB logic or rules; rules are written once. |
| `MigrationChecksum` is a static class | One algorithm, no configuration, no interface to mock (YAGNI). |
| `MigrationPlanner` is a pure function | Deterministic and trivially testable; used by status, validate, dry-run and migrate. |
| Plan is built *after* the lock | A plan computed earlier can be stale. |
| Hand-written argument parser instead of System.CommandLine | Four commands and six options; no dependency, full control of exit codes. Revisit if commands grow. |
| `Microsoft.Extensions.DependencyInjection` in the CLI only | Composition root; Core stays container-free. |
| Provider chosen by an explicit `switch` | No reflection or plugin loading. |
| History schema unchanged | Existing `db_migrations` rows and checksums keep working; no migration of metadata needed. |
| Duplicate descriptions rejected | `db_migrations.migration_name` is unique; failing early beats failing mid-run. |

## Adding a provider (e.g. SQL Server)

1. New project implementing `IMigrationDatabase`/`IMigrationSession` (own lock, own history DDL, own transaction rules; do
   not assume transactional DDL).
2. Add its name to `ProviderNames.Supported` and a case in `DependencyInjection.CreateDatabase`.
3. Reuse the same integration test scenarios against the new provider.

Nothing in discovery, checksum, validation, planning, the runner or command handlers changes.
