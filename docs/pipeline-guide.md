# Pipeline guide

How to run `dg-migrate` from CI/CD. The tool does not know about environments: each run migrates the one database named by
`DG_MIGRATION_CONNECTION_STRING`. Add as many targets as your process has (development, test, staging, production, a
customer database, ...) and give each its own connection string. For the basics see [Getting started](getting-started.md).

## Prerequisites

| Item | Requirement |
|---|---|
| Runner | Docker. Nothing else; the image carries the .NET runtime. |
| Image | `ghcr.io/devmonklabs/dg-migrate:<version>`. Pin an exact version, never `latest`. |
| Network | The runner must reach each target database host/port (PostgreSQL 5432). Open the firewall/security group from the pipeline's egress IPs, or use a self-hosted runner inside the network. |
| Database | Already created, with a migration user. The tool never provisions databases. |
| Credentials | A dedicated **migration user** with DDL rights on the target schema, separate from the application's runtime user. Store each connection string as a secret scoped to its target and expose it as `DG_MIGRATION_CONNECTION_STRING`. |

## Pipeline shape

Every target uses the same three steps, in this order, before the application release that needs the new schema:

1. `validate --files-only`: no database; run it on every change.
2. `status` (and optionally `migrate --dry-run`): shows exactly what is about to run, in the job log.
3. `migrate`: applies pending migrations. Make the application release depend on this step.

Promote the same commit through your targets in your own order, with whatever approval gates you need. Only the secret differs.

## GitHub Actions example

One reusable job definition, applied to any target. Replace `<target>` with the name of a GitHub Environment that holds that
target's `DG_MIGRATION_CONNECTION_STRING` secret (and its approval rules, if any).

```yaml
name: migrate
on:
  workflow_dispatch:
    inputs:
      target: { description: 'GitHub Environment to migrate', required: true }

jobs:
  migrate:
    runs-on: ubuntu-latest
    environment: ${{ inputs.target }}
    env:
      DG_MIGRATION_CONNECTION_STRING: ${{ secrets.DG_MIGRATION_CONNECTION_STRING }}
      DG: docker run --rm -v ${{ github.workspace }}:/work -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0
    steps:
      - uses: actions/checkout@v4
      - run: $DG validate --files-only
      - run: $DG status
      - run: $DG migrate --lock-timeout 300
```

Call this job (or `workflow_call` it) from your release pipeline for each target, and make the application deploy job
`needs:` the migration job. Any non-zero exit fails the job and blocks everything after it. Exit code 3 means history and
files disagree (someone edited an applied file, or branches produced an out-of-order version): fix the files, never the
history table. The same three commands work in any other CI system.

## Operating notes

- Migrations run one transaction each. If a run fails, earlier migrations stay committed; fix the failing file (it was
  never recorded) and re-run. Ctrl+C / job cancellation rolls back the in-flight migration.
- Two pipelines running at once is safe: the second waits for the lock (`--lock-timeout`), then finds nothing to do.
- Long DDL on big tables holds locks in the application database; schedule accordingly.
- One run targets exactly one database; never share a database between targets.
- Rollback is a new forward migration.

## Versioning and release (maintainers)

SemVer, single source `VersionPrefix` in `Directory.Build.props`. Pushing a tag `vX.Y.Z` (or `vX.Y.Z-rc.N`) runs
`docker-image.yml`, which builds a multi-arch image and pushes `ghcr.io/<owner>/dg-migrate:X.Y.Z`. Nothing is published
from branches or pull requests. A new package is private until its visibility is set to public in the organization's
package settings.
