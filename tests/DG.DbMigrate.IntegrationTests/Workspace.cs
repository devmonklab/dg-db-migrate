using DG.DbMigrate.Cli;
using Npgsql;

namespace DG.DbMigrate.IntegrationTests;

/// <summary>A temp consuming project (config + migration directories) wired to one throw-away database.</summary>
internal sealed class Workspace : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dgm-it-" + Guid.NewGuid().ToString("N"));

    public Workspace(string connectionString, params string[] directories)
    {
        ConnectionString = connectionString;
        foreach (var d in directories.DefaultIfEmpty("sql"))
        {
            Directory.CreateDirectory(Path.Combine(_root, d));
        }

        var list = string.Join(", ", directories.DefaultIfEmpty("sql").Select(d => $"\"./{d}\""));
        File.WriteAllText(ConfigPath, $$"""{ "provider": "postgresql", "directories": [{{list}}] }""");
    }

    public string ConnectionString { get; }
    public string ConfigPath => Path.Combine(_root, "dbmigration.json");

    public string Add(string relativePath, string sql)
    {
        var path = Path.Combine(_root, relativePath);
        File.WriteAllText(path, sql);
        return path;
    }

    public void Delete(string relativePath) => File.Delete(Path.Combine(_root, relativePath));

    public async Task<(int Code, string Out, string Err)> RunAsync(CancellationToken ct, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await CliHost.RunAsync(
            [.. args, "--config", ConfigPath], output, error,
            name => name == "DG_MIGRATION_CONNECTION_STRING" ? ConnectionString : null, _root, ct);
        return (code, output.ToString(), error.ToString());
    }

    public Task<(int Code, string Out, string Err)> RunAsync(params string[] args) => RunAsync(CancellationToken.None, args);

    public async Task<T?> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, connection);
        var value = await cmd.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    public Task ExecAsync(string sql) => ScalarAsync<object>(sql);

    public Task<bool> TableExistsAsync(string table) => ScalarAsync<bool>($"SELECT to_regclass('{table}') IS NOT NULL");

    public Task<long> HistoryCountAsync() => ScalarAsync<long>("SELECT count(*) FROM db_migrations");

    /// <summary>Advisory locks held in this database; polls briefly because a closed backend disappears asynchronously.</summary>
    public async Task<long> AdvisoryLocksAfterSettlingAsync()
    {
        long count = 0;
        for (var i = 0; i < 50; i++)
        {
            count = await ScalarAsync<long>("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");
            if (count == 0)
            {
                break;
            }

            await Task.Delay(100);
        }

        return count;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
