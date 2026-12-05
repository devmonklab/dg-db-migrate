# DG Database Migration Tool

SQL-first, forward-only database migrations, shipped as a Docker image: **`ghcr.io/devmonklabs/dg-migrate`**.
PostgreSQL first. It works with any repository or technology stack: it only reads the SQL folders you list and needs no
SDK, package or code reference in the consuming project.

## Run

```bash
docker run --rm -v "$PWD:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0 <command>
```

The container reads `dbmigration.json` from `/work` (the mounted repository folder). To avoid the long command, alias it:

```bash
alias dg-migrate='docker run --rm -v "$PWD:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0'
```

The examples below use `dg-migrate` for that command. Local build: `docker build -t dg-migrate:local .`

## Use

1. `dg-migrate init` creates `dbmigration.json` (never overwrites). List the folders that contain your SQL:

   ```json
   {
     "provider": "postgresql",
     "directories": [
       "./src/Identity/Database",
       "./src/Ticketing/Persistence/Scripts"
     ]
   }
   ```

   Folders can have any name or depth; relative paths resolve against the config file. Only `*.sql` files directly inside
   a listed folder are used (no recursion, no project-file traversal).

2. Name files `<version>_<snake_case_description>.sql`. New projects should use a UTC timestamp:
   `20261203153000_create_users.sql` (`0001_create_users.sql` style numbers also work).

3. Give the tool the connection string through the environment (never the config file):

   ```bash
   export DG_MIGRATION_CONNECTION_STRING="Host=db;Database=app;Username=migrator;Password=..."
   ```

4. Run:

   ```bash
   dg-migrate validate --files-only   # files only, no database
   dg-migrate status                  # applied / pending / problems (read-only)
   dg-migrate validate                # files + history consistency (read-only)
   dg-migrate migrate --dry-run       # what would run (read-only)
   dg-migrate migrate                 # apply pending migrations
   ```

Use `--config <path>` to pick a
specific config file; otherwise `./dbmigration.json` is used and nothing else is searched.

## What it guarantees

- All directories are merged into one list; versions must be globally unique and are ordered **numerically**.
- An applied migration whose file changed (**Modified**), disappeared (**Missing**), or an unapplied one older than the
  newest applied (**OutOfOrder**) blocks the run with exit code 3. Nothing is silently repaired.
- Each migration and its history row commit in one transaction. A failure rolls back that migration only; earlier ones
  stay committed and later ones do not run. Re-running resumes from committed history.
- A database-wide advisory lock on the same connection serialises concurrent runners.
- `status`, `validate` and `--dry-run` never create a database, table or lock.

Exit codes: `0` ok · `1` bad arguments/config · `2` invalid files · `3` history integrity violation ·
`4` migration failed · `5` lock timeout · `6` connection failed/lost · `7` cancelled · `10` unexpected.

## Limitations (read before adopting)

- Only **transaction-compatible** SQL is supported. Do not put `BEGIN/COMMIT`, `CREATE INDEX CONCURRENTLY`, `VACUUM`,
  or advisory-lock calls in a migration; the tool does not (and cannot reliably) detect them. Scripts are trusted,
  reviewed deployment code.
- Forward-only: no undo, no repeatable migrations, no baseline command (see [CLI reference](docs/cli-reference.md)).
- It never creates the database; create it (and a least-privilege migration user) first.
- PostgreSQL only for now; the provider boundary is in place for others.

## Docs

[CLI reference](docs/cli-reference.md) · [Configuration reference](docs/configuration-reference.md) ·
[Deployment guide (DEV/UAT/PROD)](docs/deployment-guide.md) · [Developer guide](docs/developer-guide.md) ·
[Architecture](docs/architecture.md) · [Testing guide](docs/testing-guide.md) ·
Samples: [`samples/SingleProject`](samples/SingleProject), [`samples/MultiProject`](samples/MultiProject).
