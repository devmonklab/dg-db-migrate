namespace DG.DbMigrate.Core.Models;

public enum MigrationState
{
    /// <summary>Recorded in history and the file is unchanged.</summary>
    Applied,
    /// <summary>Not yet applied and newer than every applied migration.</summary>
    Pending,
    /// <summary>Applied, but the file's checksum no longer matches the recorded checksum.</summary>
    Modified,
    /// <summary>Recorded in history but the file cannot be found in any configured directory.</summary>
    Missing,
    /// <summary>Not applied, but older than the highest applied version.</summary>
    OutOfOrder,
    /// <summary>The history row is not marked as successfully applied.</summary>
    Invalid,
}

public sealed record MigrationStatusEntry(
    long Version,
    string Description,
    MigrationState State,
    string? FileName,
    DateTimeOffset? AppliedOn,
    string? Detail);

/// <summary>The side-effect-free result of comparing discovered migrations with applied history.</summary>
public sealed record MigrationPlan(
    IReadOnlyList<MigrationStatusEntry> Entries,
    IReadOnlyList<MigrationFile> Pending)
{
    /// <summary>Entries that must block execution (modified, missing, out-of-order, invalid).</summary>
    public IReadOnlyList<MigrationStatusEntry> Violations =>
        Entries.Where(e => e.State is not (MigrationState.Applied or MigrationState.Pending)).ToList();

    public bool IsBlocked => Entries.Any(e => e.State is not (MigrationState.Applied or MigrationState.Pending));
}
