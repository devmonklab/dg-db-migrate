namespace DG.DbMigrate.Core.Models;

/// <summary>
/// One difference between the schema the migration files define and the actual database. A resolved drift was repaired;
/// a blocking one that is unresolved fails the run. <see cref="Detail"/> says what happened or what to do.
/// </summary>
public sealed record SchemaDrift(string Target, string Detail, bool Resolved, bool Blocking, bool DataLoss = false);

/// <summary><see cref="SkippedReason"/> is set when the expected schema could not be built, so nothing was compared.</summary>
public sealed record SchemaCheck(IReadOnlyList<SchemaDrift> Drifts, string? SkippedReason = null)
{
    public static SchemaCheck Empty { get; } = new([]);
}
