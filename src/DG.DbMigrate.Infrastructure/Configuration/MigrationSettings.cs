namespace DG.DbMigrate.Infrastructure.Configuration;

/// <summary>Resolved, validated configuration. Directories are absolute and verified to exist.</summary>
public sealed record MigrationSettings(
    string ConfigFilePath,
    string Provider,
    IReadOnlyList<string> Directories,
    TimeSpan LockTimeout,
    TimeSpan CommandTimeout)
{
    public const string ConnectionStringVariable = "DG_MIGRATION_CONNECTION_STRING";
    public static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(300);
}
