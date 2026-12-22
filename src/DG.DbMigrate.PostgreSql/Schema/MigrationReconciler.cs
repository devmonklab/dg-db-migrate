using System.Diagnostics;
using System.Text.RegularExpressions;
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
        var final = before is null || after is null ? null : await reference.GetAsync(reference.Files.Count, cancellationToken) ?? after;

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var stored = await ReadStoredColumnsAsync(transaction, cancellationToken);
        var stopwatch = Stopwatch.StartNew();
        var leaves = new List<(string Statement, bool Skipped)>();
        foreach (var statement in statements)
        {
            await ReplayAsync(transaction, statement, leaves, cancellationToken);
        }

        stored.ExceptWith(await ReadStoredColumnsAsync(transaction, cancellationToken));
        if (stored.Count > 0)
        {
            throw new InvalidOperationException(
                "it was not adopted: completing it would drop existing columns or tables and their data. Nothing was changed.");
        }

        List<string> problems;
        if (before is null || after is null || final is null)
        {
            problems = await VerifyAloneAsync(transaction, leaves, cancellationToken);
            if (problems.Count > 0)
            {
                throw new InvalidOperationException(
                    $"it was not adopted: the full schema check is unavailable ({reference.Failure}) and these effects cannot be verified on their own. Nothing was changed."
                    + string.Concat(problems.Select(p => Environment.NewLine + "  - " + p)));
            }
        }
        else
        {
            // What this migration adds or changes must now be there; the state a later migration produces is also accepted.
            var actual = await SchemaSnapshot.ReadAsync(connection, transaction, cancellationToken);
            var effects = after
                .Where(a => !before.TryGetValue(a.Key, out var old) || old.Def != a.Value.Def)
                .Where(a => !(actual.TryGetValue(a.Key, out var now) && final.TryGetValue(a.Key, out var later) && now.Def == later.Def))
                .ToDictionary(a => a.Key, a => a.Value);
            problems = (await SchemaRepair.RunAsync(connection, transaction, effects, after, cancellationToken))
                .Where(d => !d.Resolved).Select(d => $"{d.Target}: {d.Detail}").ToList();

            actual = await SchemaSnapshot.ReadAsync(connection, transaction, cancellationToken);
            problems.AddRange(before.Keys.Where(k => !after.ContainsKey(k) && !final.ContainsKey(k) && actual.ContainsKey(k))
                .Select(k => $"{k}: should have been removed by this migration"));

            if (problems.Count > 0)
            {
                throw new InvalidOperationException(
                    "it conflicts with the existing schema. Nothing was changed." + string.Concat(problems.Select(p => Environment.NewLine + "  - " + p)));
            }
        }

        stopwatch.Stop();
        await history.InsertAsync(transaction, migration, stopwatch.ElapsedMilliseconds, cancellationToken, "reconciled");
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Runs one statement; an object that is already there is skipped. A multi-action ALTER TABLE is retried one action at a
    /// time, so the actions that are still missing are applied.
    /// </summary>
    private async Task ReplayAsync(NpgsqlTransaction transaction, string statement, List<(string, bool)> leaves, CancellationToken cancellationToken)
    {
        await transaction.SaveAsync("dg_statement", cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
            leaves.Add((statement, false));
        }
        catch (PostgresException ex) when (AlreadyEstablished(ex, statement))
        {
            await transaction.RollbackAsync("dg_statement", cancellationToken);
            var parts = SqlStatements.SplitActions(statement);
            if (parts is { Count: > 1 })
            {
                foreach (var part in parts)
                {
                    await ReplayAsync(transaction, part, leaves, cancellationToken);
                }
            }
            else
            {
                leaves.Add((statement, true));
            }
        }
    }

    /// <summary>
    /// Without a reference schema: each effect is checked on its own. A column, a check/unique constraint or an index that
    /// already exists is compared with what the statement would create, using a throw-away temporary table. Removals are
    /// established by the object being gone. Anything else must have been created by this very run.
    /// </summary>
    private async Task<List<string>> VerifyAloneAsync(NpgsqlTransaction transaction, List<(string Statement, bool Skipped)> leaves, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        foreach (var (statement, skipped) in leaves)
        {
            var text = statement.Length > 80 ? statement[..80] + "..." : statement;
            if (SqlStatements.IsRepeatable(statement)
                || statement.StartsWith("DROP", StringComparison.OrdinalIgnoreCase)
                || (SqlStatements.AlterTableParts(statement) is { } d && d.Action.StartsWith("DROP", StringComparison.OrdinalIgnoreCase))
                || (skipped && statement.StartsWith("CREATE EXTENSION", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string? mismatch;
            try
            {
                mismatch = await ProbeAsync(transaction, statement, cancellationToken);
                if (mismatch == NotProbeable)
                {
                    // A statement that ran (and is not an IF NOT EXISTS no-op) created exactly what it says.
                    mismatch = skipped || Regex.IsMatch(statement, @"\bIF\s+NOT\s+EXISTS\b", RegexOptions.IgnoreCase)
                        ? "cannot be verified without the full schema check" : null;
                }
            }
            catch (PostgresException ex)
            {
                mismatch = $"could not be checked ({ex.MessageText})";
            }

            if (mismatch is not null)
            {
                problems.Add($"{text}: {mismatch}");
            }
        }

        return problems;
    }

    private const string NotProbeable = "\0";

    /// <summary>Null when the statement's effect is established; <see cref="NotProbeable"/> for other kinds; otherwise why not.</summary>
    private async Task<string?> ProbeAsync(NpgsqlTransaction transaction, string statement, CancellationToken cancellationToken)
    {
        var index = SqlStatements.CreateIndex(statement);
        var alter = SqlStatements.AlterTableParts(statement);
        var column = alter is null ? System.Text.RegularExpressions.Match.Empty : SqlStatements.AddColumn(alter.Value.Action);
        var constraint = alter is null ? System.Text.RegularExpressions.Match.Empty : SqlStatements.AddConstraint(alter.Value.Action);

        if (index.Success)
        {
            var table = index.Groups["table"].Value;
            var name = SqlStatements.Unquote(index.Groups["name"].Value);
            var probe = $"CREATE {(index.Groups["unique"].Success ? "UNIQUE " : "")}INDEX {index.Groups["name"].Value} ON pg_temp.dg_probe{index.Groups["rest"].Value}";
            return await CompareAsync(transaction, table, probe,
                "SELECT regexp_replace(pg_get_indexdef(i.indexrelid), '^CREATE (UNIQUE )?INDEX \\S+ ON (ONLY )?\\S+ ', 'CREATE \\1INDEX ') FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = {0}::regclass AND c.relname = @name",
                name, cancellationToken);
        }

        if (alter is { } a && column.Success)
        {
            if (column.Groups["def"].Value.Contains("REFERENCES", StringComparison.OrdinalIgnoreCase))
            {
                return NotProbeable;
            }

            var name = SqlStatements.Unquote(column.Groups["col"].Value);
            var probe = $"CREATE TEMP TABLE dg_probe ({column.Groups["col"].Value} {column.Groups["def"].Value})";
            return await CompareAsync(transaction, a.Table, probe,
                "SELECT format_type(t.atttypid, t.atttypmod) || '|' || t.attnotnull::text || '|' || coalesce(pg_get_expr(d.adbin, d.adrelid), '') || '|' || t.attidentity::text || '|' || t.attgenerated::text "
                + "FROM pg_attribute t LEFT JOIN pg_attrdef d ON d.adrelid = t.attrelid AND d.adnum = t.attnum WHERE t.attrelid = {0}::regclass AND t.attname = @name AND NOT t.attisdropped",
                name, cancellationToken, createsTable: true);
        }

        if (alter is { } b && constraint.Success && !Regex.IsMatch(constraint.Groups["def"].Value, @"^\s*(FOREIGN\s+KEY|EXCLUDE)\b|\bUSING\s+INDEX\b", RegexOptions.IgnoreCase))
        {
            var name = SqlStatements.Unquote(constraint.Groups["name"].Value);
            var probe = $"ALTER TABLE pg_temp.dg_probe ADD CONSTRAINT {constraint.Groups["name"].Value} {constraint.Groups["def"].Value}";
            return await CompareAsync(transaction, b.Table, probe,
                "SELECT pg_get_constraintdef(k.oid) FROM pg_constraint k WHERE k.conrelid = {0}::regclass AND k.conname = @name",
                name, cancellationToken);
        }

        return NotProbeable;
    }

    private async Task<string?> CompareAsync(NpgsqlTransaction transaction, string table, string probe, string query, string name, CancellationToken cancellationToken, bool createsTable = false)
    {
        async Task<string?> ReadAsync(string relation)
        {
            await using var command = new NpgsqlCommand(query.Replace("{0}", "@rel", StringComparison.Ordinal), connection, transaction);
            command.Parameters.AddWithValue("rel", relation);
            command.Parameters.AddWithValue("name", name);
            return (await command.ExecuteScalarAsync(cancellationToken)) as string;
        }

        await transaction.SaveAsync("dg_probe", cancellationToken);
        try
        {
            var actual = await ReadAsync(table);
            if (actual is null)
            {
                return "not found in the database";
            }

            await using (var create = new NpgsqlCommand(
                createsTable ? probe : $"CREATE TEMP TABLE dg_probe (LIKE {table} INCLUDING DEFAULTS INCLUDING GENERATED)", connection, transaction))
            {
                await create.ExecuteNonQueryAsync(cancellationToken);
            }

            if (!createsTable)
            {
                await using var apply = new NpgsqlCommand(probe, connection, transaction);
                await apply.ExecuteNonQueryAsync(cancellationToken);
            }

            var expected = await ReadAsync("pg_temp.dg_probe");
            return expected == actual ? null : $"exists but differs (expected {expected}, found {actual})";
        }
        finally
        {
            await transaction.RollbackAsync("dg_probe", cancellationToken);
        }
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
