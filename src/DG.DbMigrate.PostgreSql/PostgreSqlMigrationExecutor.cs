using System.Diagnostics;
using DG.DbMigrate.Core.Models;
using Npgsql;

namespace DG.DbMigrate.PostgreSql;

/// <summary>Runs one migration and its history row in a single transaction.</summary>
internal sealed class PostgreSqlMigrationExecutor(NpgsqlConnection connection, PostgreSqlHistoryStore history)
{
    public async Task ExecuteAsync(MigrationFile migration, CancellationToken cancellationToken)
    {
        // Disposing an uncommitted transaction rolls it back, including on cancellation or failure.
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var stopwatch = Stopwatch.StartNew();
        await using (var command = new NpgsqlCommand(migration.Content, connection, transaction))
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        stopwatch.Stop();

        await history.InsertAsync(transaction, migration, stopwatch.ElapsedMilliseconds, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
