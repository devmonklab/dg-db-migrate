using DG.DbMigrate.Core.Models;
using Npgsql;

namespace DG.DbMigrate.PostgreSql;

/// <summary>
/// The <c>db_migrations</c> history table. The schema is frozen so databases created by any release keep working.
/// </summary>
internal sealed class PostgreSqlHistoryStore(NpgsqlConnection connection)
{
    public const string TableName = "db_migrations";

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"""
            CREATE TABLE IF NOT EXISTS {TableName} (
                id BIGSERIAL PRIMARY KEY,
                migration_number BIGINT NOT NULL,
                migration_name VARCHAR(255) NOT NULL,
                checksum VARCHAR(128) NOT NULL,
                applied_on TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                status VARCHAR(20) NOT NULL DEFAULT 'SUCCESS',
                execution_time_ms BIGINT,
                executed_by VARCHAR(255),
                tool_version VARCHAR(50),
                CONSTRAINT uq_{TableName}_number UNIQUE (migration_number),
                CONSTRAINT uq_{TableName}_name UNIQUE (migration_name)
            );
            """, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Read-only. A missing table is a fresh database, not an error.</summary>
    public async Task<IReadOnlyList<AppliedMigration>> ReadAsync(CancellationToken cancellationToken)
    {
        await using (var exists = new NpgsqlCommand("SELECT to_regclass(@table) IS NOT NULL", connection))
        {
            exists.Parameters.AddWithValue("table", TableName);
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
            {
                return [];
            }
        }

        await using var command = new NpgsqlCommand(
            $"SELECT migration_number, migration_name, checksum, applied_on, status FROM {TableName} ORDER BY migration_number", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var rows = new List<AppliedMigration>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new AppliedMigration(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetString(4)));
        }

        return rows;
    }

    public async Task InsertAsync(NpgsqlTransaction transaction, MigrationFile migration, long elapsedMs, CancellationToken cancellationToken, string? marker = null)
    {
        await using var command = new NpgsqlCommand($"""
            INSERT INTO {TableName} (migration_number, migration_name, checksum, status, execution_time_ms, executed_by, tool_version)
            VALUES (@version, @name, @checksum, 'SUCCESS', @elapsed, @executedBy, @toolVersion)
            """, connection, transaction);
        command.Parameters.AddWithValue("version", migration.Version);
        command.Parameters.AddWithValue("name", migration.Description);
        command.Parameters.AddWithValue("checksum", migration.Checksum);
        command.Parameters.AddWithValue("elapsed", elapsedMs);
        var user = string.IsNullOrEmpty(Environment.UserName) ? "system" : Environment.UserName;
        // Baselined and reconciled rows were not simply executed; executed_by makes that visible in the frozen schema.
        command.Parameters.AddWithValue("executedBy", marker is null ? user : $"{marker} ({user})");
        command.Parameters.AddWithValue("toolVersion", Core.ToolVersion.Current);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
