namespace DG.DbMigrate.Core.Models;

/// <summary>A row of the migration history table (<c>db_migrations</c>).</summary>
public sealed record AppliedMigration(
    long Version,
    string Description,
    string Checksum,
    DateTimeOffset AppliedOn,
    string Status)
{
    public const string SuccessStatus = "SUCCESS";

    public bool IsSuccessful => string.Equals(Status, SuccessStatus, StringComparison.OrdinalIgnoreCase);
}
