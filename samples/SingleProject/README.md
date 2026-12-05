# Single-folder sample

One SQL folder (`src/SampleApp/Persistence/Sql`) listed in `dbmigration.json`. The tool does not care what technology the
rest of the repository uses; it only reads the listed folders.

```bash
docker compose run --rm migrate validate --files-only
docker compose run --rm migrate status
docker compose run --rm migrate migrate --dry-run
docker compose run --rm migrate migrate
docker compose run --rm migrate migrate     # second run: "Database is up to date."
docker compose down
```

Add a migration: create `<UTC timestamp>_describe_change.sql` (for example `20261204100000_add_index.sql`) in the folder.
