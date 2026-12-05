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
| `migrate` | yes | yes | Lock → ensure history → read history → plan → apply sequentially. |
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

## Exit codes

`0` success · `1` invalid arguments or configuration · `2` migration files invalid · `3` history integrity violation ·
`4` migration execution failed · `5` lock timeout · `6` database connection failed or lost · `7` cancelled (Ctrl+C) ·
`10` unexpected error. Mapping lives in one place: `src/DG.DbMigrate.Cli/ExitCodes.cs`.

## Behavioural notes

- Connection string: only `DG_MIGRATION_CONNECTION_STRING`. There is no `--connection` option (arguments are visible in
  process listings). Error output is scrubbed of the connection string and password.
- Ctrl+C cancels the in-flight statement, rolls back the current migration, releases the lock, exits 7.
- If the database session is lost mid-run (server restart, `pg_terminate_backend`, network), the server rolls back the
  open transaction and drops the lock; the tool exits 6 and commits nothing further.
- Failed migrations are never retried automatically.
