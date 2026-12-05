# Multi-folder sample

Three modules (Identity, Ticketing, Payment), each with a differently named SQL folder. All are listed in one
`dbmigration.json`; the single global version sequence orders them (Payment's migration sorts after Ticketing's because
of its version, not its folder).

```bash
docker compose run --rm migrate validate --files-only
docker compose run --rm migrate status
docker compose run --rm migrate migrate
docker compose down
```

Add a migration: create `<UTC timestamp>_describe_change.sql` in any of the listed folders.
