## Prerequisites

| Item | Requirement |
|---|---|
| Runner | Docker. Nothing else; the image carries the .NET runtime. |
| Image | `ghcr.io/devmonklabs/dg-migrate:<version>`, public. Pin an exact version, never `latest`. |
| Network | The runner must reach the database host/port (PostgreSQL 5432). Open the firewall/security group from the pipeline's egress IPs, or use a self-hosted runner inside the network. |
| Database | Already created. Create it and the migration user out of band; the tool never provisions databases. |
| Credentials | A dedicated **migration user** with DDL rights on the target schema, separate from the application's runtime user. Store the connection string as an environment-scoped secret exposed as `DG_MIGRATION_CONNECTION_STRING`. |
| PROD approval | Configure the GitHub Environment `prod` with required reviewers; the migration job is the gated step. |

## Consuming repository

Add `dbmigration.json` (`docker run ... init` creates one) next to your SQL folders and commit it, together with the
pinned image version in your pipeline. Upgrade by changing the version in a PR; CI runs `validate --files-only` and a
dry run against DEV before merge.

## GitHub Actions example

```yaml
name: deploy
on:
  push:
    tags: ['release/*']        # deploy approved release commits only

env:
  DG: docker run --rm -v ${{ github.workspace }}:/work -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:1.0.0

jobs:
  migrate-dev:
    runs-on: ubuntu-latest
    environment: dev
    env: { DG_MIGRATION_CONNECTION_STRING: "${{ secrets.DG_MIGRATION_CONNECTION_STRING }}" }
    steps:
      - uses: actions/checkout@v4          # the tagged commit = the approved release SQL files
      - run: $DG validate --files-only
      - run: $DG migrate --dry-run
      - run: $DG migrate

  deploy-dev:
    needs: migrate-dev                     # application deploys only if migration succeeded
    runs-on: ubuntu-latest
    environment: dev
    steps:
      - run: echo "deploy application to DEV"

  migrate-uat:
    needs: deploy-dev
    runs-on: ubuntu-latest
    environment: uat                       # secrets differ per environment
    env: { DG_MIGRATION_CONNECTION_STRING: "${{ secrets.DG_MIGRATION_CONNECTION_STRING }}" }
    steps:
      - uses: actions/checkout@v4
      - run: $DG migrate

  migrate-prod:
    needs: migrate-uat
    runs-on: ubuntu-latest
    environment: prod                      # required reviewers = production approval
    env: { DG_MIGRATION_CONNECTION_STRING: "${{ secrets.DG_MIGRATION_CONNECTION_STRING }}" }
    steps:
      - uses: actions/checkout@v4
      - run: $DG status                    # shows exactly what is about to run, in the job log
      - run: $DG migrate --lock-timeout 300

  deploy-prod:
    needs: migrate-prod                    # a failed migration (non-zero exit) stops here
    runs-on: ubuntu-latest
    environment: prod
    steps:
      - run: echo "deploy application to PROD"
```

Any non-zero exit fails the job, which blocks every `needs:` job after it. Exit code 3 means history and files disagree
(someone edited an applied file, or branches produced an out-of-order version): fix the files, never the history table.

## Operating notes

- Migrations run one transaction each. If a run fails, earlier migrations stay committed; fix the failing file (it was
  never recorded) and re-run. Ctrl+C / job cancellation rolls back the in-flight migration.
- Two pipelines running at once is safe: the second waits for the lock (`--lock-timeout`), then finds nothing to do.
- Long DDL on big tables holds locks in the application database; schedule accordingly.
- Do not point DEV/UAT/PROD at the same database; one execution targets exactly one database.
- Rollback is a new forward migration.

## Versioning and release

SemVer, single source `VersionPrefix` in `Directory.Build.props`. Pushing a tag `vX.Y.Z` (or `vX.Y.Z-rc.N`) runs
`docker-image.yml`, which builds a multi-arch image and pushes `ghcr.io/<owner>/dg-migrate:X.Y.Z`. Nothing is published
from branches or pull requests.
