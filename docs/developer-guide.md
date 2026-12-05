# Developer guide

## Build and test

```bash
dotnet build DG.DbMigrate.slnx
dotnet test  DG.DbMigrate.slnx            # integration tests need Docker (Testcontainers)
dotnet test  DG.DbMigrate.slnx --filter "FullyQualifiedName!~IntegrationTests"
docker build -t dg-migrate:local .
```

Warnings are errors; analyzers run in the build. Central package versions live in `Directory.Packages.props`; the
product version lives only in `Directory.Build.props` (`VersionPrefix`).

## Writing migrations (for consuming teams)

- Use UTC timestamps for new files: `date -u +%Y%m%d%H%M%S` → `20261203153000_add_orders_index.sql`.
- Write plain, idempotency-agnostic SQL that is safe inside one transaction. Avoid `BEGIN/COMMIT`,
  `CREATE INDEX CONCURRENTLY`, `VACUUM`, advisory-lock calls.
- Never edit an applied file. Add a new migration.
- **Parallel branches:** branch A and B both add migrations; A merges and deploys first. When B rebases, B's file is now
  OutOfOrder if its version is lower than A's applied one. Rename B's file to a fresh timestamp (`git mv`), re-run
  `dg-migrate validate`, then merge. Timestamps make collisions rare; the tool makes the rest loud.
- Migrations may live in any project's folder; add the folder to `directories`. The single global version sequence is what
  orders them, never the folder order.

## Conventions

- Small cohesive classes, constructor injection, immutable records, `CancellationToken` on every async call.
- Exceptions carry file paths and versions; messages must never contain connection strings or SQL bodies.
- Do not add abstractions "for later". See [architecture](architecture.md) for what is deliberately absent.
