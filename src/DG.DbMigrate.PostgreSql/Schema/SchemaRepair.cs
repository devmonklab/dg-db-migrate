using System.Text.RegularExpressions;
using DG.DbMigrate.Core.Models;
using Npgsql;

namespace DG.DbMigrate.PostgreSql.Schema;

/// <summary>
/// Brings actual objects up to their expected definitions using only statements that add or widen (plus restoring
/// defaults and nullability). Nothing is ever dropped or truncated; PostgreSQL validates existing rows itself.
/// </summary>
internal static partial class SchemaRepair
{
    private sealed record Difference(
        string Id, SchemaItem Expected, bool IsMissing, IReadOnlyList<string> Fix, string Detail, bool Blocking, bool DataLoss = false);

    private static readonly string[] KindOrder =
    [
        "schema", "extension", "type", "function", "sequence", "table", "column",
        "primary key", "unique constraint", "constraint", "foreign key", "index", "view", "trigger",
    ];

    /// <summary>
    /// Repairs what it safely can among <paramref name="expected"/> (keyed like a snapshot) and reports every difference.
    /// Pass a transaction to repair inside it; otherwise each statement commits on its own.
    /// </summary>
    public static async Task<List<SchemaDrift>> RunAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, IReadOnlyDictionary<string, SchemaItem> expected,
        IReadOnlyDictionary<string, SchemaItem> allExpected, CancellationToken cancellationToken)
    {
        var actual = await SchemaSnapshot.ReadAsync(connection, transaction, cancellationToken);
        var initial = Compare(expected, actual, allExpected);
        var errors = new Dictionary<string, string>();
        var remaining = initial;

        // Later passes pick up objects that depended on something repaired in an earlier one.
        for (var pass = 0; pass < 3 && remaining.Any(d => d.Fix.Count > 0); pass++)
        {
            foreach (var difference in remaining.OrderBy(d => Array.IndexOf(KindOrder, d.Expected.Kind)))
            {
                foreach (var sql in difference.Fix)
                {
                    var error = await TryExecuteAsync(connection, transaction, sql, cancellationToken);
                    if (error is not null)
                    {
                        errors[difference.Id] = error;
                        break;
                    }
                }
            }

            actual = await SchemaSnapshot.ReadAsync(connection, transaction, cancellationToken);
            remaining = Compare(expected, actual, allExpected);
        }

        var unresolved = remaining.Select(d => d.Id).ToHashSet();
        var recreated = initial.Where(d => d is { IsMissing: true, Expected.Kind: "table" }).Select(d => d.Expected.Key).ToHashSet();
        var stillMissing = remaining.Where(d => d is { IsMissing: true, Expected.Kind: "table" }).Select(d => d.Expected.Key).ToHashSet();
        var drifts = initial
            // Columns and constraints of a recreated table are part of that one drift.
            .Where(d => !unresolved.Contains(d.Id) && !recreated.Contains(d.Expected.Parent))
            .Select(d => new SchemaDrift(d.Id, d.DataLoss ? $"{d.Detail}, restored; previously stored data was not recovered" : $"{d.Detail}, restored",
                Resolved: true, d.Blocking, d.DataLoss))
            .ToList();
        drifts.AddRange(remaining.Where(d => !stillMissing.Contains(d.Expected.Parent)).Select(d => new SchemaDrift(
            d.Id, errors.TryGetValue(d.Id, out var e) ? $"{d.Detail}; repair failed: {e}" : d.Detail, Resolved: false, d.Blocking)));
        return drifts;
    }

    /// <summary>Objects in the database that no migration defines. They are preserved, only reported.</summary>
    public static async Task<List<SchemaDrift>> ExtrasAsync(
        NpgsqlConnection connection, IReadOnlyDictionary<string, SchemaItem> expected, CancellationToken cancellationToken)
    {
        var actual = await SchemaSnapshot.ReadAsync(connection, null, cancellationToken);
        return actual
            .Where(a => !expected.ContainsKey(a.Key))
            // Children of an extra table are covered by the table itself.
            .Where(a => !(actual.ContainsKey("table " + a.Value.Parent) && !expected.ContainsKey("table " + a.Value.Parent)))
            // The same definition under another name satisfies an expected object; it is not an extra.
            .Where(a => !expected.Any(e => !actual.ContainsKey(e.Key) && Equivalent(e.Value, a.Value)))
            .OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => new SchemaDrift(a.Key, a.Value.Kind switch
            {
                "column" when a.Value is { NotNull: true, Default: null, Generated: false } =>
                    "extra NOT NULL column without a default, preserved; inserts that omit it will fail",
                "constraint" or "unique constraint" or "foreign key" or "primary key" =>
                    $"extra {a.Value.Def}, preserved; it may reject writes the migrations allow",
                _ => "not defined by any migration, preserved",
            }, Resolved: false, Blocking: false))
            .ToList();
    }

    private static bool Equivalent(SchemaItem a, SchemaItem b) =>
        a.Kind == b.Kind && a.Parent == b.Parent && a.Def == b.Def
        && a.Kind is "index" or "constraint" or "unique constraint" or "foreign key" or "primary key";

    private static List<Difference> Compare(
        IReadOnlyDictionary<string, SchemaItem> expected, IReadOnlyDictionary<string, SchemaItem> actual,
        IReadOnlyDictionary<string, SchemaItem> allExpected)
    {
        var differences = new List<Difference>();
        foreach (var (id, e) in expected)
        {
            if (!actual.TryGetValue(id, out var a))
            {
                if (!actual.Any(other => !allExpected.ContainsKey(other.Key) && Equivalent(e, other.Value)))
                {
                    differences.Add(Missing(id, e, actual, allExpected));
                }
            }
            else if (a.Def != e.Def)
            {
                differences.Add(e.Kind == "column" ? ColumnDiffers(id, e, a)
                    : new Difference(id, e, false, [], $"definition differs (expected: {e.Def}; actual: {a.Def}); change it manually", Blocking: true));
            }
        }

        return differences;
    }

    private static Difference Missing(
        string id, SchemaItem e, IReadOnlyDictionary<string, SchemaItem> actual, IReadOnlyDictionary<string, SchemaItem> allExpected)
    {
        Difference Add(string sql, bool dataLoss = false) => new(id, e, true, [sql], "missing", Blocking: true, dataLoss);
        Difference Block(string why) => new(id, e, true, [], "missing; " + why, Blocking: true);
        var extras = actual.Where(a => a.Value.Kind == e.Kind && !allExpected.ContainsKey(a.Key)).Select(a => a.Value).ToList();

        switch (e.Kind)
        {
            case "table":
                var shape = Shape(allExpected.Values, e.Key);
                if (shape.Length > 0 && extras.FirstOrDefault(t => Shape(actual.Values, t.Key) == shape) is { } twin)
                {
                    return Block($"{twin.Key} has the same columns, so it may have been renamed; rename it back");
                }

                return e.Create is null ? Block("this kind of table cannot be rebuilt automatically") : Add(e.Create, dataLoss: true);

            case "column":
                var existingTable = actual.ContainsKey("table " + e.Parent);
                if (existingTable && extras.FirstOrDefault(c => c.Parent == e.Parent && c.Type == e.Type) is { } renamed)
                {
                    return Block($"{renamed.Key} has the same type, so it may have been renamed; rename it back");
                }

                if (existingTable && (e.PrimaryKey || e.Generated))
                {
                    return Block("key, identity or generated values cannot be reconstructed; restore from a backup");
                }

                // Identity columns are only rebuilt on the empty table that was just recreated. Def is "notnull identity ...".
                var identity = e.Def.Split(' ')[1];
                if (e.Generated && identity is not ("a" or "d"))
                {
                    return Block("generated columns must be restored manually");
                }

                var clause = e.Generated ? $" GENERATED {(identity == "a" ? "ALWAYS" : "BY DEFAULT")} AS IDENTITY"
                    : (e.Default is null ? "" : " DEFAULT " + e.Default) + (e.NotNull ? " NOT NULL" : "");
                return Add($"ALTER TABLE {e.Parent} ADD COLUMN {e.Key[(e.Parent.Length + 1)..]} {e.Type}{clause}", dataLoss: existingTable);

            case "sequence":
                return e.Parent.Length > 0 && !actual.ContainsKey("table " + e.Parent)
                    ? Add(e.Create!)
                    : Block("recreating it would restart numbering and could reuse keys; recreate it manually");

            default:
                return e.Create is null ? Block("cannot be rebuilt automatically") : Add(e.Create);
        }
    }

    private static string Shape(IEnumerable<SchemaItem> items, string table) => string.Join(',', items
        .Where(c => c.Kind == "column" && c.Parent == table)
        .Select(c => c.Key[table.Length..] + " " + c.Type).Order(StringComparer.Ordinal));

    private static Difference ColumnDiffers(string id, SchemaItem e, SchemaItem a)
    {
        var alter = $"ALTER TABLE {e.Parent} ALTER COLUMN {e.Key[(e.Parent.Length + 1)..]}";
        var fix = new List<string>();
        var detail = new List<string>();
        var blocking = false;

        if (e.Type != a.Type)
        {
            if (Widens(a.Type, e.Type))
            {
                fix.Add($"{alter} TYPE {e.Type}");
                detail.Add($"type is {a.Type}, expected {e.Type}");
                blocking = true;
            }
            else if (Widens(e.Type, a.Type))
            {
                detail.Add($"type is {a.Type}, expected {e.Type}; the wider type is preserved");
            }
            else
            {
                detail.Add($"type is {a.Type}, expected {e.Type}; converting it is not safe, convert it manually");
                blocking = true;
            }
        }

        if (e.NotNull != a.NotNull)
        {
            if (e.NotNull)
            {
                fix.Add($"{alter} SET NOT NULL");
            }
            else if (!a.PrimaryKey)
            {
                fix.Add($"{alter} DROP NOT NULL");
            }

            detail.Add(e.NotNull ? "should be NOT NULL" : "should be nullable");
            blocking = true;
        }

        if (e.Default != a.Default)
        {
            if (e.Default is not null && !e.Generated)
            {
                fix.Add($"{alter} SET DEFAULT {e.Default}");
                detail.Add($"default is {a.Default ?? "not set"}, expected {e.Default}");
                blocking = true;
            }
            else
            {
                detail.Add($"unexpected default {a.Default}, preserved");
            }
        }

        if (detail.Count == 0)
        {
            detail.Add($"identity, generation or collation differs (expected: {e.Def}; actual: {a.Def})");
            blocking = true;
        }

        return new Difference(id, e, false, fix, string.Join("; ", detail), blocking);
    }

    /// <summary>True when every value of <paramref name="from"/> fits in <paramref name="to"/> unchanged.</summary>
    internal static bool Widens(string from, string to)
    {
        string[] integers = ["smallint", "integer", "bigint"];
        var (f, t) = (Array.IndexOf(integers, from), Array.IndexOf(integers, to));
        if (f >= 0 && t >= 0)
        {
            return t > f;
        }

        var source = Varchar().Match(from);
        if (source.Success)
        {
            var target = Varchar().Match(to);
            return to is "text" or "character varying" || (target.Success && Number(target, 1) > Number(source, 1));
        }

        if (from == "character varying")
        {
            return to == "text";
        }

        var (n, m) = (Numeric().Match(from), Numeric().Match(to));
        if (!n.Success)
        {
            return false;
        }

        return to == "numeric"
            || (m.Success && from != to && Number(m, 2) >= Number(n, 2) && Number(m, 1) - Number(m, 2) >= Number(n, 1) - Number(n, 2));

        static int Number(Match match, int group) => int.Parse(match.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string?> TryExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        try
        {
            if (transaction is not null)
            {
                await transaction.SaveAsync("dg_repair", cancellationToken);
            }

            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return null;
        }
        catch (PostgresException ex)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync("dg_repair", cancellationToken);
            }

            return ex.MessageText;
        }
    }

    [GeneratedRegex(@"^character varying\((\d+)\)$")]
    private static partial Regex Varchar();

    [GeneratedRegex(@"^numeric\((\d+),(\d+)\)$")]
    private static partial Regex Numeric();
}
