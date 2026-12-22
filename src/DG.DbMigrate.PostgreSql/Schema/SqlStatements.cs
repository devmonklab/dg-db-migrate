using System.Text;
using System.Text.RegularExpressions;

namespace DG.DbMigrate.PostgreSql.Schema;

/// <summary>Just enough SQL reading to replay a script one statement at a time. Not a parser.</summary>
internal static partial class SqlStatements
{
    /// <summary>Splits on top-level semicolons; comments are dropped, quoted and dollar-quoted text is kept intact.</summary>
    public static IReadOnlyList<string> Split(string sql)
    {
        var statements = new List<string>();
        var current = new StringBuilder();
        foreach (Match token in Token().Matches(sql))
        {
            if (token.Value == ";")
            {
                Flush();
            }
            else
            {
                var comment = token.Value.StartsWith("--", StringComparison.Ordinal) || token.Value.StartsWith("/*", StringComparison.Ordinal);
                current.Append(comment ? " " : token.Value);
            }
        }

        Flush();
        return statements;

        void Flush()
        {
            var text = current.ToString().Trim();
            current.Clear();
            if (text.Length > 0)
            {
                statements.Add(text);
            }
        }
    }

    /// <summary>Schema statements whose effects the snapshot can verify, so an "already exists" failure may be skipped.</summary>
    public static bool IsVerifiableDdl(string statement) => VerifiableDdl().IsMatch(statement);

    /// <summary>Statements that are harmless to run again.</summary>
    public static bool IsRepeatable(string statement) => Repeatable().IsMatch(statement);

    /// <summary>A statement with effects outside one database; it must never be replayed in a reference database.</summary>
    public static bool TouchesCluster(string statement) => Cluster().IsMatch(statement);

    /// <summary>
    /// Splits <c>ALTER TABLE t a1, a2</c> into <c>ALTER TABLE t a1</c>, <c>ALTER TABLE t a2</c>. Null when it is not an ALTER TABLE.
    /// </summary>
    public static IReadOnlyList<string>? SplitActions(string statement)
    {
        var header = AlterTable().Match(statement);
        if (!header.Success)
        {
            return null;
        }

        var actions = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        foreach (Match token in Token().Matches(header.Groups["actions"].Value))
        {
            depth += token.Value == "(" ? 1 : token.Value == ")" ? -1 : 0;
            if (token.Value == "," && depth == 0)
            {
                actions.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(token.Value);
            }
        }

        actions.Add(current.ToString().Trim());
        var prefix = statement[..header.Groups["actions"].Index];
        return [.. actions.Select(a => prefix + a)];
    }

    /// <summary>The table name as written, and the single action, of an <c>ALTER TABLE t action</c> statement.</summary>
    public static (string Table, string Action)? AlterTableParts(string statement)
    {
        var m = AlterTable().Match(statement);
        return m.Success ? (m.Groups["name"].Value, m.Groups["actions"].Value.Trim()) : null;
    }

    public static Match AddColumn(string action) => AddColumnPattern().Match(action);

    public static Match AddConstraint(string action) => AddConstraintPattern().Match(action);

    public static Match CreateIndex(string statement) => CreateIndexPattern().Match(statement);

    /// <summary>The name an identifier refers to: quotes removed, unquoted names folded to lower case.</summary>
    public static string Unquote(string identifier)
        => identifier.StartsWith('"') ? identifier[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : identifier.ToLowerInvariant();

    private const string Ident = "(?:\"(?:\"\"|[^\"])*\"|[\\w$]+)";

    [GeneratedRegex("^ALTER\\s+TABLE\\s+(?:IF\\s+EXISTS\\s+)?(?:ONLY\\s+)?(?<name>" + Ident + "(?:\\s*\\.\\s*" + Ident + ")?)\\s+(?<actions>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AlterTable();

    [GeneratedRegex("^ADD\\s+(?:COLUMN\\s+(?:IF\\s+NOT\\s+EXISTS\\s+)?|(?!(?:CONSTRAINT|PRIMARY|UNIQUE|CHECK|FOREIGN|EXCLUDE)\\b))(?<col>" + Ident + ")\\s+(?<def>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AddColumnPattern();

    [GeneratedRegex("^ADD\\s+CONSTRAINT\\s+(?<name>" + Ident + ")\\s+(?<def>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AddConstraintPattern();

    [GeneratedRegex("^CREATE\\s+(?<unique>UNIQUE\\s+)?INDEX\\s+(?:IF\\s+NOT\\s+EXISTS\\s+)?(?<name>" + Ident + ")\\s+ON\\s+(?:ONLY\\s+)?(?<table>" + Ident + "(?:\\s*\\.\\s*" + Ident + ")?)(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CreateIndexPattern();

    // Comments, E'' strings, strings, quoted identifiers, dollar quotes, words, then any single character.
    [GeneratedRegex("""--[^\n]*|/\*(?>/\*(?<depth>)|\*/(?<-depth>)|(?!\*/).)*\*/|\b[Ee]'(?:\\.|''|[^'\\])*'|'(?:''|[^'])*'|"(?:""|[^"])*"|(?<![\w$])\$(?<tag>[A-Za-z_]\w*|)\$.*?\$\k<tag>\$|[\w$]+|.""", RegexOptions.Singleline)]
    private static partial Regex Token();

    [GeneratedRegex("""
        ^(CREATE\s+(OR\s+REPLACE\s+)?((UNLOGGED\s+)?TABLE(?!.*\bAS\s+(SELECT|WITH)\b)|(UNIQUE\s+)?INDEX|SEQUENCE|SCHEMA|(MATERIALIZED\s+)?VIEW|FUNCTION|PROCEDURE|TRIGGER|EXTENSION|TYPE\s+\S+\s+AS\s+ENUM)\b
        |ALTER\s+TABLE\b(?!.*\b(ATTACH|DETACH)\b)
        |ALTER\s+TYPE\b
        |DROP\s+(TABLE|INDEX|SEQUENCE|SCHEMA|(MATERIALIZED\s+)?VIEW|FUNCTION|PROCEDURE|TRIGGER|TYPE|EXTENSION)\b)
        """, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex VerifiableDdl();

    [GeneratedRegex(@"^(COMMENT\s+ON|GRANT|REVOKE|SET)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Repeatable();

    [GeneratedRegex(@"\b(CREATE|ALTER|DROP)\s+(ROLE|USER|GROUP|DATABASE|TABLESPACE|SUBSCRIPTION|SERVER)\b|^ALTER\s+SYSTEM\b|\bdblink\w*\s*\(|^COPY\b.*\bPROGRAM\b|^(GRANT|REVOKE)\b.*\bON\s+DATABASE\b",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Cluster();
}
