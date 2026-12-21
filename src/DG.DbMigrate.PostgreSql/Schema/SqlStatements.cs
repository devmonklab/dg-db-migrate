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

    /// <summary>Statements with effects outside one database; these must never be replayed in a reference database.</summary>
    public static bool TouchesCluster(string sql) => Split(sql).Any(s => Cluster().IsMatch(s));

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
