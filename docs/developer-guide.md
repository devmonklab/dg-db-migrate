# Developer guide (contributing to the tool)

Using the tool in a project? See [Getting started](getting-started.md).

## Build and test

```bash
dotnet build DG.DbMigrate.slnx
dotnet test  DG.DbMigrate.slnx            # integration tests need Docker (Testcontainers)
dotnet test  DG.DbMigrate.slnx --filter "FullyQualifiedName!~IntegrationTests"
docker build -t dg-migrate:local .
```

Warnings are errors; analyzers run in the build. Central package versions live in `Directory.Packages.props`; the
product version lives only in `Directory.Build.props` (`VersionPrefix`).

## Conventions

- Small cohesive classes, constructor injection, immutable records, `CancellationToken` on every async call.
- Exceptions carry file paths and versions; messages must never contain connection strings or SQL bodies.
- Do not add abstractions "for later". See [architecture](architecture.md) for what is deliberately absent.
