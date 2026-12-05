# Testing guide

| Suite | Project | Needs | What it proves |
|---|---|---|---|
| Unit | `DG.DbMigrate.UnitTests` | nothing | Parser, numeric ordering, checksum compatibility, validator, planner states, runner call order/abort rules (fakes), config, directory handling, architecture boundaries |
| CLI | `DG.DbMigrate.Cli.Tests` | nothing | Argument parsing, exit-code mapping, `init`, `--version/--help`, files-only validation, secret scrubbing |
| Integration | `DG.DbMigrate.IntegrationTests` | Docker **or** `DG_TEST_PG_ADMIN_CONNECTION` | Real PostgreSQL 16: fresh/existing DB, existing-history compatibility, idempotency, multi-directory, rollback of SQL and of history-insert failure, modified/missing/out-of-order, 4 concurrent runners, lock timeout, session termination, cancellation, read-only commands, missing DB never created |

Integration tests create a new database per test on a throw-away server; they never run against anything else. Point
`DG_TEST_PG_ADMIN_CONNECTION` only at a server you are happy to fill with `dgm_*` databases (CI uses a service container).

```bash
dotnet test DG.DbMigrate.slnx
```

CI (`.github/workflows/ci.yml`): build, unit + CLI tests, integration tests on a Postgres service container, Docker build and `--version`.
