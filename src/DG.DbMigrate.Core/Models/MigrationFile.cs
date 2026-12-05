namespace DG.DbMigrate.Core.Models;

/// <summary>A raw SQL file as read from a source, before its name has been parsed.</summary>
public sealed record RawMigrationScript(string FullPath, string FileName, string Content);

/// <summary>
/// An immutable snapshot of a validated migration. The SQL that was validated and checksummed
/// (<see cref="Content"/>) is exactly the SQL that is executed.
/// </summary>
public sealed record MigrationFile(
    long Version,
    string Description,
    string FileName,
    string FullPath,
    string Content,
    string Checksum);
