using System.Text.RegularExpressions;
using Npgsql;

namespace DG.DbMigrate.PostgreSql.Schema;

/// <summary>
/// One schema object. <see cref="Def"/> is what gets compared; <see cref="Create"/> is the statement that adds it when
/// missing (null when it cannot be rebuilt safely). The remaining fields drive non-destructive column repairs.
/// </summary>
internal sealed record SchemaItem(
    string Kind, string Key, string Parent, string Def, string? Create,
    string Type = "", bool NotNull = false, string? Default = null, bool Generated = false, bool PrimaryKey = false);

/// <summary>The user objects of one database, read from the catalogs. Read-only.</summary>
internal static partial class SchemaSnapshot
{
    private const string Query = """
        WITH ns AS (
            SELECT oid, nspname FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname <> 'information_schema'
        ), ext AS (
            SELECT objid FROM pg_depend WHERE deptype = 'e'
        ), rel AS (
            SELECT c.*, format('%I.%I', ns.nspname, c.relname) AS q FROM pg_class c JOIN ns ON ns.oid = c.relnamespace
            WHERE c.oid NOT IN (SELECT objid FROM ext) AND c.relname NOT IN ('db_migrations', 'db_migrations_id_seq')
        )
        SELECT 'schema' AS kind, quote_ident(nspname) AS key, '' AS parent, '' AS def, format('CREATE SCHEMA %I', nspname) AS create_sql,
               '' AS type, false AS notnull, NULL::text AS dflt, false AS generated, false AS pk
        FROM ns WHERE nspname <> 'public' AND oid NOT IN (SELECT objid FROM ext)
        UNION ALL
        SELECT 'extension', quote_ident(extname), '', '', format('CREATE EXTENSION %I', extname), '', false, NULL, false, false
        FROM pg_extension WHERE extname <> 'plpgsql'
        UNION ALL
        SELECT 'type', format('%I.%I', ns.nspname, t.typname), '', string_agg(quote_literal(e.enumlabel), ', ' ORDER BY e.enumsortorder),
               format('CREATE TYPE %I.%I AS ENUM (%s)', ns.nspname, t.typname, string_agg(quote_literal(e.enumlabel), ', ' ORDER BY e.enumsortorder)),
               '', false, NULL, false, false
        FROM pg_type t JOIN ns ON ns.oid = t.typnamespace JOIN pg_enum e ON e.enumtypid = t.oid
        WHERE t.oid NOT IN (SELECT objid FROM ext) GROUP BY ns.nspname, t.typname
        UNION ALL
        SELECT 'sequence', r.q, coalesce((SELECT o.q FROM pg_depend d JOIN rel o ON o.oid = d.refobjid WHERE d.objid = r.oid AND d.deptype = 'a' LIMIT 1), ''),
               format('%s %s %s %s %s', s.seqtypid::regtype, s.seqincrement, s.seqmin, s.seqmax, s.seqcycle),
               format('CREATE SEQUENCE %s AS %s INCREMENT %s MINVALUE %s MAXVALUE %s START %s', r.q, s.seqtypid::regtype, s.seqincrement, s.seqmin, s.seqmax, s.seqstart),
               '', false, NULL, false, false
        FROM rel r JOIN pg_sequence s ON s.seqrelid = r.oid
        WHERE NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = r.oid AND d.deptype = 'i')
        UNION ALL
        SELECT 'table', r.q, '', concat(r.relkind, CASE WHEN r.relispartition THEN ' partition' END),
               CASE WHEN r.relkind = 'r' AND NOT r.relispartition THEN format('CREATE TABLE %s ()', r.q) END, '', false, NULL, false, false
        FROM rel r WHERE r.relkind IN ('r', 'p', 'f')
        UNION ALL
        SELECT 'column', format('%s.%I', r.q, a.attname), r.q,
               concat_ws(' ', a.attnotnull, a.attidentity, a.attgenerated, format_type(a.atttypid, a.atttypmod), a.attcollation::regcollation, pg_get_expr(d.adbin, d.adrelid)),
               NULL, format_type(a.atttypid, a.atttypmod), a.attnotnull, pg_get_expr(d.adbin, d.adrelid), a.attidentity <> '' OR a.attgenerated <> '',
               EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conrelid = r.oid AND k.contype = 'p' AND a.attnum = ANY (k.conkey))
        FROM rel r JOIN pg_attribute a ON a.attrelid = r.oid AND a.attnum > 0 AND NOT a.attisdropped
        LEFT JOIN pg_attrdef d ON d.adrelid = r.oid AND d.adnum = a.attnum
        WHERE r.relkind IN ('r', 'p', 'f')
        UNION ALL
        SELECT CASE k.contype WHEN 'f' THEN 'foreign key' WHEN 'p' THEN 'primary key' WHEN 'u' THEN 'unique constraint' ELSE 'constraint' END,
               format('%s.%I', r.q, k.conname), r.q, pg_get_constraintdef(k.oid),
               format('ALTER TABLE %s ADD CONSTRAINT %I %s', r.q, k.conname, pg_get_constraintdef(k.oid)), '', false, NULL, false, false
        FROM rel r JOIN pg_constraint k ON k.conrelid = r.oid WHERE k.contype IN ('p', 'u', 'f', 'c', 'x')
        UNION ALL
        SELECT 'index', i.q, r.q, pg_get_indexdef(i.oid), pg_get_indexdef(i.oid), '', false, NULL, false, false
        FROM rel r JOIN pg_index x ON x.indrelid = r.oid JOIN rel i ON i.oid = x.indexrelid
        WHERE NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conindid = i.oid AND k.contype IN ('p', 'u', 'x'))
          AND NOT EXISTS (SELECT 1 FROM pg_inherits h WHERE h.inhrelid = i.oid)
        UNION ALL
        SELECT 'view', r.q, '', concat(r.relkind, ' ', pg_get_viewdef(r.oid)),
               format('CREATE %s %s AS %s', CASE r.relkind WHEN 'm' THEN 'MATERIALIZED VIEW' ELSE 'VIEW' END, r.q, pg_get_viewdef(r.oid)), '', false, NULL, false, false
        FROM rel r WHERE r.relkind IN ('v', 'm')
        UNION ALL
        SELECT 'function', format('%I.%I(%s)', ns.nspname, p.proname, pg_get_function_identity_arguments(p.oid)), '',
               replace(pg_get_functiondef(p.oid), E'\r', ''), pg_get_functiondef(p.oid), '', false, NULL, false, false
        FROM pg_proc p JOIN ns ON ns.oid = p.pronamespace WHERE p.prokind IN ('f', 'p') AND p.oid NOT IN (SELECT objid FROM ext)
        UNION ALL
        SELECT 'trigger', format('%s.%I', r.q, t.tgname), r.q, pg_get_triggerdef(t.oid), pg_get_triggerdef(t.oid), '', false, NULL, false, false
        FROM rel r JOIN pg_trigger t ON t.tgrelid = r.oid WHERE NOT t.tgisinternal AND t.tgparentid = 0
        """;

    /// <summary>Items keyed by "kind qualified-name". Inside <paramref name="transaction"/> when one is given.</summary>
    public static async Task<IReadOnlyDictionary<string, SchemaItem>> ReadAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var own = transaction is null ? await connection.BeginTransactionAsync(cancellationToken) : null;
        var current = transaction ?? own!;

        // With only pg_catalog on the path every name is printed schema-qualified, so definitions are comparable.
        await using (var narrow = new NpgsqlCommand("SAVEPOINT dg_snapshot; SET LOCAL search_path = pg_catalog", connection, current))
        {
            await narrow.ExecuteNonQueryAsync(cancellationToken);
        }

        var items = new Dictionary<string, SchemaItem>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand(Query, connection, current))
        await using (var r = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await r.ReadAsync(cancellationToken))
            {
                var kind = r.GetString(0);
                var def = r.GetString(3);
                if (kind == "index")
                {
                    def = IndexName().Replace(def, "INDEX ON ", 1);
                }

                var item = new SchemaItem(kind, r.GetString(1), r.GetString(2), def, r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetString(5), r.GetBoolean(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetBoolean(8), r.GetBoolean(9));
                items[kind + " " + item.Key] = item;
            }
        }

        // Undoes only the search_path change.
        await using var restore = new NpgsqlCommand("ROLLBACK TO SAVEPOINT dg_snapshot", connection, current);
        await restore.ExecuteNonQueryAsync(cancellationToken);
        return items;
    }

    [GeneratedRegex("INDEX .+? ON ")]
    private static partial Regex IndexName();
}
