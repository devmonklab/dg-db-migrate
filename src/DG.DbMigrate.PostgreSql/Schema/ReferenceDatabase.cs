using DG.DbMigrate.Core.Models;
using Npgsql;

namespace DG.DbMigrate.PostgreSql.Schema;

/// <summary>
/// The expected schema: the migration files replayed, in order, into a throw-away database on the same server.
/// The target database is never touched. Needs the CREATEDB permission.
/// </summary>
internal sealed class ReferenceDatabase(string connectionString, string searchPath, IReadOnlyList<MigrationFile> files) : IAsyncDisposable
{
    private readonly string _name = "dg_migrate_ref_" + Guid.NewGuid().ToString("N");
    private readonly Dictionary<int, IReadOnlyDictionary<string, SchemaItem>> _snapshots = [];
    private NpgsqlConnection? _connection;
    private int _replayed;
    private bool _created;

    /// <summary>Why <see cref="GetAsync"/> returned null.</summary>
    public string? Failure { get; private set; }

    public IReadOnlyList<MigrationFile> Files => files;

    /// <summary>The schema after the first <paramref name="count"/> files, or null when it cannot be built.</summary>
    public async Task<IReadOnlyDictionary<string, SchemaItem>?> GetAsync(int count, CancellationToken cancellationToken)
    {
        if (_snapshots.TryGetValue(count, out var cached))
        {
            return cached;
        }

        if (Failure is not null)
        {
            return null;
        }

        try
        {
            _connection ??= await CreateAsync(cancellationToken);

            // Snapshots are taken on the way, so earlier states stay available without replaying again.
            while (true)
            {
                if (!_snapshots.ContainsKey(_replayed))
                {
                    _snapshots[_replayed] = await SchemaSnapshot.ReadAsync(_connection, null, cancellationToken);
                }

                if (_replayed >= count)
                {
                    return _snapshots[count];
                }

                var file = files[_replayed];
                var statements = SqlStatements.Split(file.Content);

                // One transaction per file, as the real run does (LOCK TABLE, ON COMMIT DROP need it).
                await using var transaction = await _connection.BeginTransactionAsync(cancellationToken);
                if (statements.Any(SqlStatements.TouchesCluster))
                {
                    // Roles, databases and the like are never created on the server from here; the database-local rest is replayed.
                    foreach (var statement in statements.Where(s => !SqlStatements.TouchesCluster(s)))
                    {
                        await using var local = new NpgsqlCommand(statement, _connection, transaction);
                        await local.ExecuteNonQueryAsync(cancellationToken);
                    }
                }
                else
                {
                    await using var command = new NpgsqlCommand(file.Content, _connection, transaction);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                _replayed++;
            }
        }
        catch (NpgsqlException ex)
        {
            var reason = ex is PostgresException pg ? pg.MessageText : ex.Message;
            Failure = _created && _replayed < files.Count
                ? $"{files[_replayed].FileName} does not run on an empty database: {reason}"
                : $"cannot create a reference database (the role needs CREATEDB): {reason}";
            return null;
        }
    }

    private async Task<NpgsqlConnection> CreateAsync(CancellationToken cancellationToken)
    {
        await using (var admin = new NpgsqlConnection(connectionString))
        {
            await admin.OpenAsync(cancellationToken);
            await using var create = new NpgsqlCommand($"CREATE DATABASE {_name} TEMPLATE template0", admin);
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        _created = true;
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Database = _name }.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        // Unqualified names must resolve as they do in the target, whose database may override the search path.
        await using var path = new NpgsqlCommand("SELECT set_config('search_path', @path, false)", connection);
        path.Parameters.AddWithValue("path", searchPath);
        await path.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        if (!_created)
        {
            return;
        }

        try
        {
            await using var admin = new NpgsqlConnection(connectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
        catch (NpgsqlException)
        {
            // shortcut: a dg_migrate_ref_* database can be left behind only if the server became unreachable; drop it by hand.
        }
    }
}
