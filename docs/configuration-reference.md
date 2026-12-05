# Configuration reference

The tool reads one JSON file, `dbmigration.json` in the current directory, or the file given by `--config`. It never
searches parent directories and never falls back to another file, so it cannot silently pick a different database.
Comments and trailing commas are allowed. Keys are case-insensitive.

```json
{
  "provider": "postgresql",
  "directories": [ "./src/Identity/Database", "../Shared/SQL", "/abs/path/sql" ],
  "lockTimeoutSeconds": 60,
  "commandTimeoutSeconds": 300
}
```

| Key | Required | Notes |
|---|---|---|
| `provider` | yes | `postgresql` (case-insensitive). Anything else is rejected. |
| `directories` | yes | One or more directories. Relative paths resolve against **the config file's folder**; absolute paths are allowed; folders of other projects are fine. Each must exist. Duplicates (after normalisation) are rejected. Only direct `*.sql` children are read. |
| `lockTimeoutSeconds` | no | Seconds to wait for the migration lock (default 60). |
| `commandTimeoutSeconds` | no | Per SQL command (default 300). |

Unknown keys are errors (this catches typos and credentials pasted into the file). The connection string is **never** read
from this file; set `DG_MIGRATION_CONNECTION_STRING`. `init` writes no credentials.

Do not rely on a conventional folder name; the tool only looks where you point it. It does not follow project
references or scan the repository.

## Environment

| Variable | Purpose |
|---|---|
| `DG_MIGRATION_CONNECTION_STRING` | Npgsql connection string for the **target database** (must already exist). Required for every command except `init` and `validate --files-only`. |

The tool opens its own unpooled connection per run, sets `Command Timeout` from `commandTimeoutSeconds` and
`Application Name=dg-migrate` unless you set one.

## Migration file rules

- Name: `<digits>_<lowercase_snake_case>.sql`, version up to 18 digits. Versions compare numerically, so `0001_a.sql` and
  `1_b.sql` are the same version and rejected as duplicates. Gaps are allowed.
- Empty or whitespace-only files are rejected. Descriptions must be unique (the history table has a unique name column).
- Non-`.sql` files are ignored.
- Checksum: SHA-256 of the UTF-8 content with CRLF/CR normalised to LF, lowercase hex. This is frozen.
