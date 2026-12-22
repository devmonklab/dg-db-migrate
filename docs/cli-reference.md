# CLI reference

```text
dg-migrate <command> [options]
```

| Command | Reads DB | Writes DB | Purpose |
|---|---|---|---|
| `init` | no | no | Write a starter `dbmigration.json` with a placeholder directory. Creates no folders. Refuses to overwrite (exit 1). |
| `status` | yes | no | Print every migration with its state. Exit 3 if any state blocks execution. |
| `validate` | yes | no | Same checks as `status`, plus a final consistent/inconsistent verdict. |
| `validate --files-only` | no | no | Validate names, empty scripts, duplicate versions/descriptions. No connection string needed. |
| `migrate --dry-run` | yes | no | Print the plan. Takes no lock, creates nothing. Reflects the state *now*; a real run re-plans after taking the lock. |
| `migrate` | yes | yes | Lock → ensure history → read history → plan → apply or reconcile sequentially → check schema drift. |
| `baseline --through <version>` | yes | yes | Adopt a database that already contains earlier scripts: record every migration with version <= `<version>` as applied **without running its SQL**. Allowed only while the history is empty; all-or-nothing in one transaction; takes the lock. `--dry-run` previews and writes nothing (creates no table). Rows are marked `executed_by = baseline (<user>)`. |
| `--version` | no | no | Print the tool version (the image tag). |
| `--help`, `-h` | no | no | Usage. |

Options: `--config <path>`, `--lock-timeout <seconds>` (default 60), `--command-timeout <seconds>` (default 300).
Timeouts can also be set in `dbmigration.json`; the CLI option wins. `--files-only` is only valid with `validate`,
`--dry-run` only with `migrate` or `baseline`; `--through` is required by, and only valid with, `baseline`.

## States

| State | Meaning | Blocks? |
|---|---|---|
| Applied | In history, checksum matches | no |
| Pending | Not applied, newer than everything applied | no (it is what `migrate` runs) |
| Modified | In history, file content differs from the recorded checksum | **yes** |
| Missing | In history, no file with that version in any configured directory | **yes** |
| OutOfOrder | Not applied but older than the highest applied version | **yes** |
| Invalid | History row whose status is not `SUCCESS` | **yes** |

Fixing OutOfOrder after parallel branches: rename your *unapplied* file to a fresh UTC timestamp version
(`git mv 20261201100000_x.sql 20261203160000_x.sql`), re-run `validate`. Never renumber a migration that has already been
applied anywhere. Never edit an applied file; add a new migration instead.

## Manually applied scripts and schema drift

`migrate` compares the database with a **reference schema**: your migration files replayed into a temporary
`dg_migrate_ref_*` database on the same server, dropped afterwards. The role needs `CREATEDB`. Without it, or when the
files do not run on an empty database, migrations still apply and the run reports *Success with warnings* with the reason.

**Script already run by hand.** When a pending script fails because its objects already exist, it is replayed statement by
statement in one transaction. It is recorded (`executed_by` = `reconciled (...)`) only if every object it defines is then
present and equal; missing pieces are added. Otherwise nothing changes and the run exits 4.

**No reference available** (no `CREATEDB`, or an earlier file does not run on an empty database). The run says so and the drift
counts read `not checked`, never `0`. A hand-run script can still be adopted on its own evidence: each `ADD COLUMN`, named
`CHECK`/`UNIQUE` constraint and `CREATE INDEX` is compared with what the statement would create (probed in a temporary table
that is rolled back), and removals are confirmed by the object being gone. Anything else that already exists, such as a table,
a function or a foreign key, is refused as unverifiable.

**Drift.** Objects the files define but the database lacks or changed:

| Found | Action |
|---|---|
| Missing column, index, constraint, view, function, trigger | recreated; a restored column or table does **not** get its old data back |
| Missing table | recreated empty |
| Changed default or nullability | restored (`NOT NULL` only if no row is null) |
| Narrower column type (`int` for `bigint`, shorter `varchar`) | widened |
| Wider column type; extra tables, columns, indexes, constraints | preserved, warning |
| Possible rename, missing key column, other type or definition change | reported as blocking, exit 3 |

Nothing is ever dropped or truncated.

**Limits**
- A script containing `INSERT`, `UPDATE`, `DELETE`, `DO` or other non-schema statements is never adopted automatically.
- A hand-run script that raises no "already exists" error (only data statements, or only `IF NOT EXISTS`) is simply run
  again. Without a unique constraint, data statements duplicate rows.
- Partitioned tables, generated non-identity columns and standalone sequences are reported, not rebuilt.
- Enum labels, grants, ownership, comments, row-level security and policies are not repaired; most are not compared.
- Statements that change server-wide objects (roles, databases, `dblink`, `ALTER SYSTEM`) are never replayed in the reference; the rest of the file is. Any effect such a statement has inside the database is therefore not in the reference.
- `status`, `validate` and `--dry-run` stay read-only and do not check for drift.

## Exit codes

`0` success · `1` invalid arguments or configuration · `2` migration files invalid · `3` history integrity violation or blocking schema drift ·
`4` migration execution failed · `5` lock timeout · `6` database connection failed or lost · `7` cancelled (Ctrl+C) ·
`10` unexpected error. Mapping lives in one place: `src/DG.DbMigrate.Cli/ExitCodes.cs`.

## Behavioural notes

- Connection string: only `DG_MIGRATION_CONNECTION_STRING`. There is no `--connection` option (arguments are visible in
  process listings). Error output is scrubbed of the connection string and password.
- Ctrl+C cancels the in-flight statement, rolls back the current migration, releases the lock, exits 7.
- If the database session is lost mid-run (server restart, `pg_terminate_backend`, network), the server rolls back the
  open transaction and drops the lock; the tool exits 6 and commits nothing further.
- Failed migrations are never retried automatically.
