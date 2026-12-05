using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Core.Planning;

/// <summary>Deterministic, side-effect-free comparison of discovered migrations with applied history.</summary>
public static class MigrationPlanner
{
    public static MigrationPlan Create(IReadOnlyList<MigrationFile> files, IReadOnlyList<AppliedMigration> history)
    {
        var fileByVersion = files.ToDictionary(f => f.Version);
        var historyByVersion = history.ToDictionary(h => h.Version);
        var highestApplied = history.Where(h => h.IsSuccessful).Select(h => h.Version).DefaultIfEmpty(long.MinValue).Max();

        var entries = new List<MigrationStatusEntry>();
        var pending = new List<MigrationFile>();

        foreach (var version in fileByVersion.Keys.Union(historyByVersion.Keys).Order())
        {
            fileByVersion.TryGetValue(version, out var file);
            historyByVersion.TryGetValue(version, out var applied);

            if (applied is not null)
            {
                var description = file?.Description ?? applied.Description;
                var (state, detail) =
                    !applied.IsSuccessful ? (MigrationState.Invalid, $"history records status '{applied.Status}', expected '{AppliedMigration.SuccessStatus}'")
                    : file is null ? (MigrationState.Missing, "applied to the database but no file with this version exists in the configured directories")
                    : !string.Equals(file.Checksum, applied.Checksum, StringComparison.OrdinalIgnoreCase)
                        ? (MigrationState.Modified, $"file '{file.FullPath}' changed after it was applied (recorded checksum {applied.Checksum}, current {file.Checksum})")
                    : (MigrationState.Applied, (string?)null);
                entries.Add(new MigrationStatusEntry(version, description, state, file?.FileName, applied.AppliedOn, detail));
            }
            else if (file is not null)
            {
                if (version < highestApplied)
                {
                    entries.Add(new MigrationStatusEntry(version, file.Description, MigrationState.OutOfOrder, file.FileName, null,
                        $"file '{file.FullPath}' is older than the highest applied version {highestApplied}; give it a newer version (e.g. a current UTC timestamp)"));
                }
                else
                {
                    entries.Add(new MigrationStatusEntry(version, file.Description, MigrationState.Pending, file.FileName, null, null));
                    pending.Add(file);
                }
            }
        }

        return new MigrationPlan(entries, pending);
    }
}
