namespace DG.DbMigrate.Core;

/// <summary>Provider identifiers accepted in configuration (compared case-insensitively).</summary>
public static class ProviderNames
{
    public const string PostgreSql = "postgresql";

    public static IReadOnlyList<string> Supported { get; } = [PostgreSql];

    public static bool TryNormalize(string? name, out string normalized)
    {
        normalized = Supported.FirstOrDefault(s => string.Equals(s, name?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        return normalized.Length > 0;
    }
}
