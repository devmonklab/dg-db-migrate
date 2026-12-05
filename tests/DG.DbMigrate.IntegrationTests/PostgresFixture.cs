using Npgsql;
using Testcontainers.PostgreSql;

namespace DG.DbMigrate.IntegrationTests;

/// <summary>
/// A disposable PostgreSQL server. Uses a Testcontainers container, or the server named by
/// DG_TEST_PG_ADMIN_CONNECTION (CI service container). Every test gets its own freshly created database,
/// so tests never touch shared data and never run against anything but a throw-away server.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    private string _adminConnectionString = "";

    public string AdminConnectionString => _adminConnectionString;

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("DG_TEST_PG_ADMIN_CONNECTION");
        if (!string.IsNullOrWhiteSpace(external))
        {
            _adminConnectionString = external;
            return;
        }

        _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = "dgm_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await cmd.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = name }.ConnectionString;
    }
}

[CollectionDefinition("postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;
