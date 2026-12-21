using System.Net.Sockets;
using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Models;
using DG.DbMigrate.PostgreSql.Schema;
using Npgsql;

namespace DG.DbMigrate.PostgreSql;

/// <summary>
/// One PostgreSQL connection. The session-level advisory lock, history reads and migration transactions all run on it,
/// so if the connection dies the lock is released by the server and no further migration can run.
/// </summary>
internal sealed class PostgreSqlMigrationSession : IMigrationSession
{
    private static readonly TimeSpan LockPollInterval = TimeSpan.FromMilliseconds(500);

    private readonly NpgsqlConnection _connection;
    private readonly PostgreSqlHistoryStore _history;
    private readonly PostgreSqlMigrationExecutor _executor;
    private readonly string _connectionString;
    private ReferenceDatabase? _reference;
    private bool _lockHeld;
    private bool _historyEnsured;

    public PostgreSqlMigrationSession(NpgsqlConnection connection, string connectionString)
    {
        _connectionString = connectionString;
        _connection = connection;
        _history = new PostgreSqlHistoryStore(connection);
        _executor = new PostgreSqlMigrationExecutor(connection, _history);
    }

    /// <summary>
    /// Deterministic 64-bit FNV-1a of "dbmm:db_migrations". Frozen: every runner must use the same key.
    /// Advisory locks are per database, so this is "one lock per migration history".
    /// </summary>
    internal static readonly long LockKey = ComputeLockKey("dbmm:" + PostgreSqlHistoryStore.TableName);

    public async Task<IReadOnlyList<AppliedMigration>> GetHistoryAsync(CancellationToken cancellationToken)
        => await GuardAsync(() => _history.ReadAsync(cancellationToken));

    public async Task AcquireLockAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var acquired = await GuardAsync(async () =>
            {
                await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", _connection);
                command.Parameters.AddWithValue("key", LockKey);
                return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
            });

            if (acquired)
            {
                _lockHeld = true;
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new MigrationLockTimeoutException(timeout);
            }

            await Task.Delay(LockPollInterval, cancellationToken);
        }
    }

    public async Task EnsureHistoryAsync(CancellationToken cancellationToken)
    {
        RequireLock();
        await GuardAsync(() => _history.EnsureAsync(cancellationToken));
        _historyEnsured = true;
    }

    public async Task<bool> ApplyAsync(MigrationFile migration, IReadOnlyList<MigrationFile> migrations, CancellationToken cancellationToken)
    {
        RequireLock();
        if (!_historyEnsured)
        {
            throw new InvalidOperationException("EnsureHistoryAsync must be called before ApplyAsync.");
        }

        try
        {
            try
            {
                await _executor.ExecuteAsync(migration, cancellationToken);
                return false;
            }
            catch (PostgresException ex) when (MigrationReconciler.Applies(ex))
            {
                var index = migrations.TakeWhile(m => m.Version < migration.Version).Count();
                try
                {
                    await new MigrationReconciler(_connection, _history).ReconcileAsync(migration, await ReferenceAsync(migrations, cancellationToken), index, cancellationToken);
                    return true;
                }
                catch (InvalidOperationException why)
                {
                    throw new InvalidOperationException($"{ex.MessageText}; {why.Message}", ex);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (IsConnectionLoss(ex))
            {
                throw new DatabaseConnectionException(
                    $"The database session was lost while applying {migration.FileName}; the migration lock was released and the migration was not committed.", ex);
            }

            throw new MigrationExecutionException(migration, ex);
        }
    }

    public async Task<SchemaCheck> CheckSchemaAsync(IReadOnlyList<MigrationFile> migrations, int appliedCount, CancellationToken cancellationToken)
    {
        RequireLock();
        return await GuardAsync(async () =>
        {
            var reference = await ReferenceAsync(migrations, cancellationToken);
            var expected = await reference.GetAsync(appliedCount, cancellationToken);
            if (expected is null)
            {
                return new SchemaCheck([], reference.Failure);
            }

            // Whatever a pending file changes may already have been run by hand; leave it to that file.
            var final = await reference.GetAsync(migrations.Count, cancellationToken) ?? expected;
            var settled = expected
                .Where(e => final.TryGetValue(e.Key, out var later) && later.Def == e.Value.Def)
                .ToDictionary(e => e.Key, e => e.Value);

            var drifts = await SchemaRepair.RunAsync(_connection, null, settled, expected, cancellationToken);
            if (appliedCount == migrations.Count)
            {
                drifts.AddRange(await SchemaRepair.ExtrasAsync(_connection, expected, cancellationToken));
            }

            return new SchemaCheck(drifts);
        });
    }

    private async Task<ReferenceDatabase> ReferenceAsync(IReadOnlyList<MigrationFile> migrations, CancellationToken cancellationToken)
    {
        if (_reference is null)
        {
            await using var command = new NpgsqlCommand("SHOW search_path", _connection);
            var searchPath = (string)(await command.ExecuteScalarAsync(cancellationToken))!;
            _reference = new ReferenceDatabase(_connectionString, searchPath, migrations);
        }

        return _reference;
    }

    public async Task BaselineAsync(IReadOnlyList<MigrationFile> migrations, CancellationToken cancellationToken)
    {
        RequireLock();
        if (!_historyEnsured)
        {
            throw new InvalidOperationException("EnsureHistoryAsync must be called before BaselineAsync.");
        }

        await GuardAsync(async () =>
        {
            await using var transaction = await _connection.BeginTransactionAsync(cancellationToken);
            foreach (var migration in migrations)
            {
                await _history.InsertAsync(transaction, migration, 0, cancellationToken, "baseline");
            }

            await transaction.CommitAsync(cancellationToken);
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_lockHeld && _connection.State == System.Data.ConnectionState.Open)
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", _connection);
                command.Parameters.AddWithValue("key", LockKey);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception)
            {
                // Closing the unpooled connection below ends the session, which releases the lock anyway.
            }
        }

        if (_reference is not null)
        {
            await _reference.DisposeAsync();
        }

        await _connection.DisposeAsync();
    }

    private void RequireLock()
    {
        if (!_lockHeld)
        {
            throw new InvalidOperationException("The migration lock must be acquired before modifying the database.");
        }
    }

    /// <summary>Runs a non-migration statement, translating a dead connection into <see cref="DatabaseConnectionException"/>.</summary>
    private async Task<T> GuardAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or MigrationLockTimeoutException) && IsConnectionLoss(ex))
        {
            throw new DatabaseConnectionException("The database session was lost.", ex);
        }
    }

    private async Task GuardAsync(Func<Task> action)
        => await GuardAsync(async () => { await action(); return true; });

    private bool IsConnectionLoss(Exception ex) => _connection.State != System.Data.ConnectionState.Open || ex switch
    {
        // 08 = connection exception; 57P01/02/03 = server shutdown, crash, or pg_terminate_backend.
        PostgresException pg => pg.SqlState.StartsWith("08", StringComparison.Ordinal) || pg.SqlState is "57P01" or "57P02" or "57P03",
        NpgsqlException { InnerException: IOException or SocketException } => true,
        IOException or SocketException => true,
        _ => false,
    };

    private static long ComputeLockKey(string text)
    {
        unchecked
        {
            var hash = (long)14695981039346656037UL;
            foreach (var c in text)
            {
                hash ^= c;
                hash *= (long)1099511628211UL;
            }

            return hash;
        }
    }
}
