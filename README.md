# DG Database Migration Tool

SQL-first, forward-only database migrations, shipped as a Docker image: **`ghcr.io/devmonklabs/dg-migrate`**.
PostgreSQL first. It works with any repository or technology stack: it only reads the SQL folders you list and needs no
SDK, package or code reference in the consuming project.

## Quick start

New to the tool? Follow the **[step-by-step guide](docs/step-by-step.md)**, or read [Getting started](docs/getting-started.md) for the reasoning. In short:

1. Create `dbmigration.json` listing the folders that contain your SQL (`init` writes a starter):

   ```json
   { "provider": "postgresql", "directories": [ "./db/migrations" ] }
   ```

   Folders can have any name or depth; relative paths resolve against the config file. Only `*.sql` files directly inside
   a listed folder are used (no recursion, no project-file traversal).

2. Name files `<version>_<snake_case_description>.sql`, preferably with a UTC timestamp:
   `20261203153000_create_users.sql` (`0001_create_users.sql` style numbers also work).

3. Run the image with your repository mounted at `/work` and the target database in
   `DG_MIGRATION_CONNECTION_STRING` (never in the config file). The tool is environment-agnostic: it migrates whichever
   database that connection string points at.

   ```bash
   docker run --rm -v "$PWD:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0 <command>
   ```

   | Command | Purpose |
   |---|---|
   | `init` | create a starter `dbmigration.json` (never overwrites) |
   | `validate --files-only` | files only, no database |
   | `status` | applied / pending / problems (read-only) |
   | `validate` | files + history consistency (read-only) |
   | `migrate --dry-run` | what would run (read-only) |
   | `migrate` | apply pending migrations, adopt ones run by hand, check for [schema drift](docs/cli-reference.md#manually-applied-scripts-and-schema-drift) |
   | `baseline --through <version>` | adopt an existing database: record old scripts as applied without running them |
   | `--version`, `--help` | tool version, built-in usage |

   Use `--config <path>` to pick a specific config file; otherwise `./dbmigration.json` is used and nothing else is searched.
   The mount syntax for `$PWD` differs per shell (PowerShell, cmd, Git Bash); see [Getting started](docs/getting-started.md#4-run-the-tool).
   A `docker compose` service avoids retyping the flags and the shell differences.

## What it guarantees

- All directories are merged into one list; versions must be globally unique and are ordered **numerically**.
- An applied migration whose file changed (**Modified**), disappeared (**Missing**), or an unapplied one older than the
  newest applied (**OutOfOrder**) blocks the run with exit code 3. History is never silently edited.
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
- Forward-only: no undo, no repeatable migrations. An existing database is adopted with `baseline` (see [Getting started](docs/getting-started.md#adopting-an-existing-database)).
- It never creates the database; create it (and a least-privilege migration user) first.
- PostgreSQL only for now; the provider boundary is in place for others.

## Docs

[Getting started](docs/getting-started.md) · [CLI reference](docs/cli-reference.md) · [Configuration reference](docs/configuration-reference.md) ·
[Pipeline guide](docs/pipeline-guide.md) · [Developer guide](docs/developer-guide.md) ·
[Architecture](docs/architecture.md) · [Testing guide](docs/testing-guide.md) ·
Samples: [`samples/SingleProject`](samples/SingleProject), [`samples/MultiProject`](samples/MultiProject).
