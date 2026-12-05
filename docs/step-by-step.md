# Step by step: add dg-migrate to your project

A linear walkthrough for a developer. Follow it top to bottom the first time. It works for any technology stack and for any
database you point it at: the tool only reads SQL files and a connection string. For the reasoning behind each rule see
[Getting started](getting-started.md).

**You need:** Docker with Docker Compose, and a PostgreSQL database that already exists, with a user that may create tables.

Every command below is run from inside your project's repository, and is the same in Bash, PowerShell, cmd and Git Bash.

---

## Part 1: One-time setup

### Step 1. Decide where your SQL files live

Pick any folder in your repository, for example `db/migrations`. Create it if it does not exist. If several modules each own
SQL, give each its own folder; you can list them all in step 3.

### Step 2. Add the `migrate` service to your `docker-compose.yml`

Open your `docker-compose.yml` (create one if the project has none) and add this service. Leave your existing services alone.

```yaml
services:
  migrate:
    image: ghcr.io/devmonklabs/dg-migrate:1.0.0
    volumes:
      - .:/work
    environment:
      DG_MIGRATION_CONNECTION_STRING: ${DG_MIGRATION_CONNECTION_STRING}
```

- `volumes` is required: it is how the tool sees your repository.
- If your database is also a service in this compose file, add `depends_on: { <db-service>: { condition: service_healthy } }`
  to `migrate` so it waits for the database.

### Step 3. Create `dbmigration.json`

Run:

```bash
docker compose run --rm migrate init
```

This creates `dbmigration.json` in your repository root. It creates no folders. Open it and replace the placeholder with
your own folders from step 1:

```json
{
  "provider": "postgresql",
  "directories": [ "./db/migrations" ]
}
```

Paths are relative to this file. Add one line per folder if you have several. Only `.sql` files directly inside each folder
are used.

> You can skip `init` and write the file by hand. It never overwrites an existing file.

### Step 4. Tell the tool which database to migrate

Create a file named `.env` next to `docker-compose.yml` containing one line:

```text
DG_MIGRATION_CONNECTION_STRING=Host=<host>;Port=5432;Database=<database>;Username=<migration user>;Password=<password>
```

Choose `<host>` like this:

| Where the database runs | Host |
|---|---|
| A service in the same `docker-compose.yml` | the service name, for example `postgres` |
| On your own machine | `host.docker.internal` (not `localhost`; inside the container that is the container itself) |
| A shared or remote server | its real host name |

Then add `.env` to your `.gitignore`. **Never commit it.** It holds a password. The same project can be migrated against any
database by using a different value here (or a different secret in a pipeline); nothing else changes.

---

## Does your database already have these scripts applied?

If the project is **new**, skip this section and go to Part 2.

If the database already contains the effects of earlier scripts that you do not want to run again, do this **instead of**
running them, after Part 1:

1. Put the old scripts in a folder listed in `dbmigration.json`, named `<version>_<description>.sql`, with versions that sort
   **before** every future script (renaming is fine; nothing has recorded them yet).
2. Check the files: `docker compose run --rm migrate validate --files-only`.
3. Confirm the database really matches those scripts. **The tool cannot check this; it trusts you.**
4. Preview, then record. Use the version of your **last old script**:

   ```bash
   docker compose run --rm migrate baseline --through 20261203093000 --dry-run
   docker compose run --rm migrate baseline --through 20261203093000
   ```

   Nothing is executed. Each old script is written to the history table with its checksum, in one transaction.
5. Run `docker compose run --rm migrate status`. Old scripts show as `Applied`; only newer ones are `Pending`.
6. From now on follow Part 2 and Part 3. `migrate` runs only the new scripts.

Do this **once per database** that already holds the old state (each existing environment). It is refused if the history table
already has rows. A brand-new empty database is never baselined: `migrate` builds it from all the scripts.

---

## Part 2: Your first migration

### Step 5. Write a migration file

In the folder from step 1, create a file named `<UTC timestamp>_<what_it_does>.sql`, for example
`db/migrations/20261206090000_create_customers.sql`:

```sql
CREATE TABLE customers (
    id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email text   NOT NULL UNIQUE
);
```

To get a timestamp: Bash `date -u +%Y%m%d%H%M%S`, PowerShell `(Get-Date).ToUniversalTime().ToString("yyyyMMddHHmmss")`.

Rules in one breath: lowercase snake_case name, a unique version number, never empty, plain SQL, **no** `BEGIN`/`COMMIT`,
`CREATE INDEX CONCURRENTLY` or `VACUUM` (the tool already wraps each file in a transaction).

### Step 6. Check the files (no database needed)

```bash
docker compose run --rm migrate validate --files-only
```

Expected: `1 migration file(s) are valid.`

### Step 7. See what is pending (read-only)

```bash
docker compose run --rm migrate status
```

Expected:

```text
  Pending      20261206090000  create_customers
0 applied, 1 pending, 0 problem(s).
```

### Step 8. Preview the run (read-only)

```bash
docker compose run --rm migrate migrate --dry-run
```

Expected: the same list, then `Dry run: 1 migration(s) would be applied. Nothing was executed or changed.`

### Step 9. Apply

```bash
docker compose run --rm migrate migrate
```

Expected: `Applying ...`, `Applied ...`, then `Applied 1 migration(s).`

### Step 10. Confirm it worked

```bash
docker compose run --rm migrate status
```

Expected: `Applied      20261206090000  create_customers` and `1 applied, 0 pending, 0 problem(s).`

Run `migrate` once more. It prints `Database is up to date.` and changes nothing: applied migrations never run twice. Your
database now has a `customers` table and the tool's own history table, `db_migrations`.

---

## Part 3: Every day after that

**Add a change:** create a new file with a new timestamp (step 5), then repeat steps 6 to 9. Never edit or delete a file that
has been applied: add a new migration instead. To undo something, write a new migration that reverses it.

**Switch to another database:** change the value in `.env` (or the pipeline secret). Run steps 7 to 9 again.

**Two branches added migrations:** if the tool reports `OutOfOrder`, rename your file to a fresh timestamp, run `validate`
again, then merge.

**Commit:** `dbmigration.json`, `docker-compose.yml`, the SQL files. Do not commit `.env`.

---

## If something goes wrong

| What you see | Exit | What to do |
|---|---|---|
| `Configuration file ... was not found` | 1 | Run from inside the repository; check that `dbmigration.json` exists and the `volumes` line is in the compose file. |
| `Migration directory ... does not exist` | 1 | A path in `directories` is wrong or still the `init` placeholder. |
| `Environment variable DG_MIGRATION_CONNECTION_STRING is not set` | 1 | Create `.env` next to `docker-compose.yml` (step 4). |
| `Could not connect to the database` | 6 | Check host, port, user, password and firewall. Local database: use `host.docker.internal`, not `localhost`. |
| `Modified ...` | 3 | You changed an applied file. Revert it and put the change in a new migration. |
| `OutOfOrder ...` | 3 | Rename the file to a newer timestamp. |
| `Migration ... failed and was rolled back` | 4 | Fix that SQL file and run `migrate` again. Earlier migrations stay applied. |
| `lock timeout` | 5 | Another run is in progress. Wait and retry. |

The full list of exit codes and rules is in [Getting started](getting-started.md#8-exit-codes).
