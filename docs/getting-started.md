# Getting started: add database migrations to your project

Prefer a linear checklist? Use the [step-by-step guide](step-by-step.md).

For a developer adopting `dg-migrate` in a project. It works with any technology stack and is the same for every
database you target (development, test, staging, production or anything else). The tool has no notion of environments:
it migrates whichever database the connection string points at. All you need is Docker and a PostgreSQL database.

## 1. What you get

- Plain `.sql` files, applied in version order, each exactly once, each in its own transaction.
- Forward-only: to undo something, write a new migration.
- Applied files are checksummed. If someone edits an applied file, the next run stops instead of silently diverging.
- Nothing to install in your project, no scripts and no SDK. The tool is a Docker image: `ghcr.io/devmonklabs/dg-migrate:1.0.0`.

## 2. Prerequisites

| Need | Detail |
|---|---|
| Docker | To run the image. |
| Database | PostgreSQL, **already created**. The tool never creates databases. |
| Migration user | A database user with DDL rights on the target schema (separate from your application's runtime user). |
| Connection string | Npgsql format, for example `Host=db;Port=5432;Database=app;Username=migrator;Password=...` |

## 3. Set up (once per project)

**a. Choose where the SQL lives.** Any folder, any name, in any module of your repo, for example `db/migrations`. The tool only
reads `*.sql` files directly inside the folders you list. It does not recurse or scan your repository.

**b. Create `dbmigration.json` in the repository root.** Write it by hand, or add the compose file from step 4 and run
`docker compose run --rm migrate init`, which writes a starter file with a placeholder `directories` entry. It creates no
folders; you point `directories` at your own SQL folders. It needs no database; Compose may warn that the connection
variable is not set, which is harmless for `init`. It never overwrites an existing file.

```json
{
  "provider": "postgresql",
  "directories": [ "./db/migrations" ]
}
```

Several folders are allowed (for example one per module). They are merged into one global sequence, so ordering comes from
the version number, never the folder. Relative paths resolve against the folder containing `dbmigration.json`.
Optional keys: `lockTimeoutSeconds` (default 60), `commandTimeoutSeconds` (default 300).

**c. Never put the connection string in that file.** Unknown keys are rejected, which catches pasted credentials. It is
read only from the environment variable `DG_MIGRATION_CONNECTION_STRING`.

## 4. Run the tool

The tool is a container with a simple contract. It is identical wherever you run it:

| Input | Value |
|---|---|
| Image | `ghcr.io/devmonklabs/dg-migrate:1.0.0` (always pin an exact version) |
| Your repository | mounted at `/work` (it reads `dbmigration.json` and the SQL folders from there) |
| Target database | environment variable `DG_MIGRATION_CONNECTION_STRING` |
| Command | `init`, `validate`, `status` or `migrate` (see below) |

Which database it migrates is decided only by the connection string you give it. Nothing in your files or in the
tool depends on the environment, so the same commit can be migrated against any database.

Add this `docker-compose.yml` next to `dbmigration.json` (if your project already has one, add just the `migrate`
service to it). It captures the contract once, so nobody has to remember the `docker run` flags. The volume is the one required piece: the container cannot see your files unless you mount them at `/work`
(the image's working directory).
The mount is writable so that `init` can create the config file; add `:ro` if you prefer a read-only mount, and run `init` separately.

```yaml
services:
  migrate:
    image: ghcr.io/devmonklabs/dg-migrate:1.0.0
    volumes:
      - .:/work
    environment:
      DG_MIGRATION_CONNECTION_STRING: ${DG_MIGRATION_CONNECTION_STRING}
```

Run any command:

```bash
docker compose run --rm migrate status
```

Without Compose the equivalent is
`docker run --rm -v "<your repo folder>:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0 status`.
The folder is written differently per shell:

| Shell | Mount |
|---|---|
| Bash, zsh (Linux, macOS, WSL) | `-v "$PWD:/work"` |
| PowerShell | `-v "${PWD}:/work"` |
| cmd.exe | `-v "%cd%:/work"` |
| Git Bash on Windows | `-v "$(pwd -W):/work"` (a plain `$PWD` is silently mis-mounted: the tool runs but sees an empty folder) |

Example, creating the config without any compose file: `docker run --rm -v "${PWD}:/work" ghcr.io/devmonklabs/dg-migrate:1.0.0 init` (PowerShell).
Docker Compose does not have this problem, which is another reason to prefer it.

**Supplying the connection string.** `${DG_MIGRATION_CONNECTION_STRING}` is filled from the environment of whoever runs
the command: a git-ignored `.env` file next to the compose file (Compose reads it automatically), a shell variable, or a
secret in your pipeline. Never commit a real value. Use a different value for each database you target.

**Reaching the database.** The container must be able to reach the host in the connection string. Inside the container,
`localhost` is the container itself; for a database on your own machine use `host.docker.internal` (Docker Desktop;
on Linux add `extra_hosts: ["host.docker.internal:host-gateway"]` to the service) or put both on the same Docker network
and use the database container's name.

Commands:

| Command | What it does |
|---|---|
| `init` | Creates a starter `dbmigration.json` with a placeholder directory; creates no folders (never overwrites). |
| `validate --files-only` | Checks the SQL files only. No database needed. |
| `status` | Shows each migration as applied or pending, plus any problems. Read-only. |
| `validate` | Files plus consistency with the database history. Read-only. |
| `migrate --dry-run` | Shows what would run. Read-only. |
| `migrate` | Applies pending migrations. |
| `baseline --through <version>` | Adopts an existing database: records scripts up to that version as applied without running them. See [Adopting an existing database](#adopting-an-existing-database). |
| `--version` | Prints the tool version. |
| `--help`, `-h` | Prints the usage and the list of commands. |

Only `migrate` writes to the database. `init` writes `dbmigration.json` and needs no database; `validate --files-only`,
`--version` and `--help` need no connection string either.

Options: `--config <path>` (default `./dbmigration.json`), `--lock-timeout <seconds>` (default 60),
`--command-timeout <seconds>` (default 300). `--files-only` works only with `validate`, `--dry-run` only with `migrate`.

To see the built-in help at any time: `docker compose run --rm migrate --help`.

## 5. Write your first migration

File name: `<version>_<snake_case_description>.sql`. Use a UTC timestamp as the version:

```bash
date -u +%Y%m%d%H%M%S      # PowerShell: (Get-Date).ToUniversalTime().ToString("yyyyMMddHHmmss")
```

`db/migrations/20261205101500_create_customers.sql`:

```sql
CREATE TABLE customers (
    id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email text   NOT NULL UNIQUE
);
```

Then:

```bash
docker compose run --rm migrate validate --files-only
docker compose run --rm migrate status
docker compose run --rm migrate migrate --dry-run
docker compose run --rm migrate migrate
docker compose run --rm migrate migrate    # second run prints: Database is up to date.
```

## 6. Rules to follow

1. **Never edit or rename an applied file.** Add a new migration instead. A changed file is reported as *Modified* and blocks the run (exit 3).
2. **Never delete an applied file** (*Missing*, exit 3).
3. **Write transaction-safe SQL.** Do not use `BEGIN`/`COMMIT`, `CREATE INDEX CONCURRENTLY`, `VACUUM` or advisory-lock calls. The tool wraps each migration in a transaction and does not detect these.
4. **Versions are unique and ordered numerically.** `0001_a.sql` and `1_b.sql` are the same version and are rejected. Descriptions must be unique. Empty files are rejected.
5. **Rollback = a new forward migration.**
6. **One migration = one logical change.** If it fails, it rolls back alone; earlier ones stay applied, and re-running resumes.
7. **Keep data and secrets out of migrations.** The SQL is stored in your repo and run as-is.

### Parallel branches

Two branches each add a migration. Branch A merges and deploys first. When B rebases, its file may now be older than what is
already applied, which is reported as *OutOfOrder* (exit 3). Fix: rename B's file to a fresh timestamp (`git mv`), run
`validate`, then merge. Timestamps make this rare, and the tool makes the rest loud.

### Adopting an existing database

Use this when the database already contains the effects of scripts that were run before you adopted the tool (by hand or by another
process), and you want those scripts tracked in the history table but **not run again**. New scripts added later run normally.

1. Put the old scripts in a folder listed in `dbmigration.json`. Name them `<version>_<description>.sql` so their versions
   sort **before** every future script. Renaming them is fine: nothing has recorded them yet.
2. Check the files: `docker compose run --rm migrate validate --files-only`.
3. Make sure the database really matches those scripts. **The tool cannot verify this.** It trusts you. If a script's changes
   are missing in the database, they will never be applied. Compare against a restored copy first if you are unsure.
4. Preview, then record. `<version>` is the version of the **last old script** (for `20261203093000_x.sql` use `20261203093000`):
   ```bash
   docker compose run --rm migrate baseline --through <version> --dry-run
   docker compose run --rm migrate baseline --through <version>
   ```
   This records each old script with its checksum, without executing any SQL, in one transaction (all or nothing).
5. `docker compose run --rm migrate status` now shows the old scripts as `Applied` and only newer ones as `Pending`.
   From here `migrate` runs only the new scripts.

Rules:
- Baseline is allowed **only while the history is empty**. If any migration has already been recorded, it is refused (exit 1) and
  nothing changes.
- Repeat it **once per database** that already holds the old state (each existing environment), using the same `--through`.
- A database that is **new** and empty must **not** be baselined: run `migrate` and every script runs, old ones included. So
  the old scripts must be able to build the schema from scratch, in order.
- Baselined files are protected like any applied file: editing one later is reported as `Modified` (exit 3).
- The rows are marked `executed_by = baseline (<user>)` with `execution_time_ms = 0`, so an audit can tell them from real runs.

## 7. Automation (any pipeline)

Any system that can run Docker can run the tool; the steps are the same everywhere:

1. **Validate the files** on every change, with no database: `validate --files-only`.
2. **Migrate a target** with that target's connection string, supplied as a secret: `status`, then `migrate`.
3. Run the migration **before** the application release that needs it, and make the release depend on it. Any non-zero
   exit code should fail the step (see exit codes below).

```bash
# Linux CI runners: "$PWD" works. Use your shell's form elsewhere (see step 4).
docker run --rm -v "$PWD:/work" ghcr.io/devmonklabs/dg-migrate:1.0.0 validate --files-only

docker run --rm -v "$PWD:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0 status
docker run --rm -v "$PWD:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0 migrate
```

Promote the same commit through your targets in whatever order your process uses; only the secret changes. Add your own
approval gate wherever you need one.

- Two runs against the same database at the same time are safe. The second waits for the lock (`--lock-timeout`), then finds nothing to do.
- One run migrates exactly one database. Give each database its own connection string.
- Upgrade the tool by changing the pinned version in a pull request. Existing history stays valid.

A complete GitHub Actions example is in the [pipeline guide](pipeline-guide.md).

## 8. Exit codes

| Code | Meaning | What to do |
|---|---|---|
| 0 | Success | |
| 1 | Bad arguments or configuration | Check `dbmigration.json` and the connection variable. |
| 2 | Invalid migration files | Fix naming, duplicates or empty files. |
| 3 | History does not match files (Modified, Missing, OutOfOrder) | Fix the files. Never edit the history table. |
| 4 | A migration failed and was rolled back | Fix that SQL and re-run. |
| 5 | Lock timeout | Another run is in progress; retry later or raise `--lock-timeout`. |
| 6 | Cannot connect, or the connection was lost | Check host, network, credentials. Nothing further was committed. |
| 7 | Cancelled (Ctrl+C) | The in-flight migration was rolled back. |
| 10 | Unexpected error | Report it with the output (credentials are scrubbed). |

## 9. Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `Configuration file ... was not found` | You are not in the folder with `dbmigration.json`, or the volume mount is wrong. The tool never searches parent folders. Use `--config`. |
| `Environment variable DG_MIGRATION_CONNECTION_STRING is not set` | Provide it to whoever runs the command: a `.env` file next to the compose file, a shell variable, or a pipeline secret (with plain `docker run`, also pass `-e DG_MIGRATION_CONNECTION_STRING`). |
| `init` says "Created /work/dbmigration.json" but no file appears | The `docker run` mount is wrong, typically `$PWD` in Git Bash on Windows. Use the mount from the table in step 4, or Docker Compose. |
| `Migration directory ... does not exist` | A listed folder is wrong. Relative paths resolve against `dbmigration.json`'s folder, inside the container that is `/work`. |
| Exit 6 (cannot connect) | Check host, port, credentials and firewall. If the database is on the machine running Docker, `localhost` is the container: use `host.docker.internal` or a shared Docker network. |
| `docker pull ... unauthorized` | The image is not public yet. Ask the maintainers, or `docker login ghcr.io`. |
| Exit 3 *Modified* | An applied file changed. Revert it and put the change in a new migration. |
| Exit 3 *OutOfOrder* | See the parallel-branches section. |

## 10. Checklist

- [ ] Each target database and its migration user exist; each connection string is kept as a secret (or git-ignored `.env`), never committed.
- [ ] `dbmigration.json` and the `migrate` service in `docker-compose.yml` committed; `.env` git-ignored.
- [ ] Files named `<UTC timestamp>_<snake_case>.sql`; no `BEGIN/COMMIT`, no `CONCURRENTLY`.
- [ ] `validate --files-only` runs on every change.
- [ ] `migrate` runs before each application release that needs it; the release depends on it.
- [ ] Image version pinned; upgrades go through a PR.
