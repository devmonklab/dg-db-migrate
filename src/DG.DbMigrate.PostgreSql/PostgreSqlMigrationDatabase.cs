using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Exceptions;
using Npgsql;

namespace DG.DbMigrate.PostgreSql;

/// <summary>PostgreSQL provider. Each session owns one dedicated, unpooled connection.</summary>
public sealed class PostgreSqlMigrationDatabase : IMigrationDatabase
{
    private readonly string _connectionString;

    public PostgreSqlMigrationDatabase(string connectionString, TimeSpan commandTimeout)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString)
            {
                // Unpooled: closing the connection ends the backend session, so the advisory lock can never leak into a pool.
                Pooling = false,
                CommandTimeout = (int)commandTimeout.TotalSeconds,
            };
            if (string.IsNullOrEmpty(builder.ApplicationName))
            {
                builder.ApplicationName = "dg-migrate";
            }

            _connectionString = builder.ConnectionString;
        }
        catch (ArgumentException)
        {
            // Deliberately do not echo the value: it contains credentials.
            throw new InvalidConfigurationException("The connection string is not a valid PostgreSQL connection string.");
        }
    }

    public async Task<IMigrationSession> OpenSessionAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return new PostgreSqlMigrationSession(connection, _connectionString);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await connection.DisposeAsync();
            throw new DatabaseConnectionException($"Could not connect to the database: {ex.Message}", ex);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
