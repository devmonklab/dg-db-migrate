using System.Diagnostics;
using DG.DbMigrate.Core.Models;
using Npgsql;

namespace DG.DbMigrate.PostgreSql.Schema;

/// <summary>
/// Completes or adopts a migration whose objects already exist (it was run by hand, fully or partly). One transaction:
/// either every effect of the script is verified and it is recorded, or nothing changes.
/// </summary>
internal sealed class MigrationReconciler(NpgsqlConnection connection, PostgreSqlHistoryStore history)
{
    // Duplicate schema / table / column / object / function / primary key, and the "already gone" counterparts.
    private static readonly HashSet<string> AlreadyDone =
        ["42P06", "42P07", "42701", "42710", "42723", "42P16", "42703", "42P01", "42704", "42883", "3F000"];

    public static bool Applies(PostgresException ex) => AlreadyDone.Contains(ex.SqlState);

    // Identifies each live column physically: a rename keeps it, dropping (even if re-created) loses it.
    private const string StoredColumns = """
        SELECT a.attrelid::text || '.' || a.attnum FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
        """;

    /// <summary>"Already exists" is a skip for any schema statement; "does not exist" only where the script removes or renames.</summary>
    private static bool AlreadyEstablished(PostgresException ex, string statement) =>
        Applies(ex) && SqlStatements.IsVerifiableDdl(statement)
        && (ex.SqlState is "42P06" or "42P07" or "42701" or "42710" or "42723" or "42P16"
            || statement.StartsWith("DROP", StringComparison.OrdinalIgnoreCase)
            || statement.Contains(" RENAME ", StringComparison.OrdinalIgnoreCase)
            || statement.Contains(" DROP ", StringComparison.OrdinalIgnoreCase));

    /// <summary>Throws <see cref="InvalidOperationException"/>, having changed nothing, when the effects cannot be established.</summary>
    public async Task ReconcileAsync(MigrationFile migration, ReferenceDatabase reference, int index, CancellationToken cancellationToken)
    {
        var statements = SqlStatements.Split(migration.Content);
        if (statements.Any(s => !SqlStatements.IsVerifiableDdl(s) && !SqlStatements.IsRepeatable(s)))
        {
            throw new InvalidOperationException(
                "if this script was already run by hand it cannot be adopted automatically, because it contains data or other statements whose effects cannot be verified. Nothing was changed.");
        }

        var before = await reference.GetAsync(index, cancellationToken);
        var after = await reference.GetAsync(index + 1, cancellationToken);
        if (before is null || after is null)
        {
            throw new InvalidOperationException($"it was not adopted: the result cannot be verified because {reference.Failure}");
        }

        var final = await reference.GetAsync(reference.Files.Count, cancellationToken) ?? after;

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var stored = await ReadStoredColumnsAsync(transaction, cancellationToken);
        var stopwatch = Stopwatch.StartNew();
        foreach (var statement in statements)
        {
            await transaction.SaveAsync("dg_statement", cancellationToken);
            try
            {
                await using var command = new NpgsqlCommand(statement, connection, transaction);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (AlreadyEstablished(ex, statement))
            {
                await transaction.RollbackAsync("dg_statement", cancellationToken);
            }
        }

        stored.ExceptWith(await ReadStoredColumnsAsync(transaction, cancellationToken));
        if (stored.Count > 0)
        {
            throw new InvalidOperationException(
                "it was not adopted: completing it would drop existing columns or tables and their data. Nothing was changed.");
        }

        // What this migration adds or changes must now be there; the state a later migration produces is also accepted.
        var actual = await SchemaSnapshot.ReadAsync(connection, transaction, cancellationToken);
        var effects = after
            .Where(a => !before.TryGetValue(a.Key, out var old) || old.Def != a.Value.Def)
            .Where(a => !(actual.TryGetValue(a.Key, out var now) && final.TryGetValue(a.Key, out var later) && now.Def == later.Def))
            .ToDictionary(a => a.Key, a => a.Value);
        var problems = (await SchemaRepair.RunAsync(connection, transaction, effects, after, cancellationToken))
            .Where(d => !d.Resolved).Select(d => $"{d.Target}: {d.Detail}").ToList();

        actual = await SchemaSnapshot.ReadAsync(connection, transaction, cancellationToken);
        problems.AddRange(before.Keys.Where(k => !after.ContainsKey(k) && !final.ContainsKey(k) && actual.ContainsKey(k))
            .Select(k => $"{k}: should have been removed by this migration"));

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "it conflicts with the existing schema. Nothing was changed." + string.Concat(problems.Select(p => Environment.NewLine + "  - " + p)));
        }

        stopwatch.Stop();
        await history.InsertAsync(transaction, migration, stopwatch.ElapsedMilliseconds, cancellationToken, "reconciled");
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<HashSet<string>> ReadStoredColumnsAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(StoredColumns, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }
}
