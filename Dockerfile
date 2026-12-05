# syntax=docker/dockerfile:1.7
# Distribution image. Mount the directory that holds dbmigration.json and the SQL folders at /work:
#   docker run --rm -v "$PWD:/work" -e DG_MIGRATION_CONNECTION_STRING ghcr.io/devmonklabs/dg-migrate:<version> migrate

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/DG.DbMigrate.Core/*.csproj src/DG.DbMigrate.Core/
COPY src/DG.DbMigrate.Infrastructure/*.csproj src/DG.DbMigrate.Infrastructure/
COPY src/DG.DbMigrate.PostgreSql/*.csproj src/DG.DbMigrate.PostgreSql/
COPY src/DG.DbMigrate.Cli/*.csproj src/DG.DbMigrate.Cli/
RUN dotnet restore src/DG.DbMigrate.Cli/DG.DbMigrate.Cli.csproj
COPY src/ src/
ARG VERSION_PREFIX=""
ARG VERSION_SUFFIX=""
RUN dotnet publish src/DG.DbMigrate.Cli/DG.DbMigrate.Cli.csproj \
      -c Release -o /app --no-restore -p:UseAppHost=false \
      ${VERSION_PREFIX:+-p:VersionPrefix=$VERSION_PREFIX} ${VERSION_SUFFIX:+-p:VersionSuffix=$VERSION_SUFFIX}

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
# Kerberos library Npgsql probes at startup; without it every run prints a harmless "libgssapi_krb5" error.
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 && rm -rf /var/lib/apt/lists/*
COPY --from=build /app /app
# Mount the consuming project here; dbmigration.json is read from the working directory.
WORKDIR /work
ENTRYPOINT ["dotnet", "/app/DG.DbMigrate.Cli.dll"]
CMD ["--help"]
