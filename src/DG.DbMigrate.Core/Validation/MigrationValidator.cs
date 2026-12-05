using DG.DbMigrate.Core.Checksums;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Models;
using DG.DbMigrate.Core.Parsing;

namespace DG.DbMigrate.Core.Validation;

/// <summary>
/// The only place that turns raw SQL files into migrations. Checks naming, empty scripts and duplicate
/// identities across the whole collection (all directories together).
/// </summary>
public static class MigrationValidator
{
    /// <exception cref="MigrationValidationException">One or more files are invalid.</exception>
    public static IReadOnlyList<MigrationFile> Build(IEnumerable<RawMigrationScript> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);

        var errors = new List<string>();
        var files = new List<MigrationFile>();

        foreach (var script in scripts.OrderBy(s => s.FullPath, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(script.FileName);
            if (!MigrationNameParser.TryParse(name, out var version, out var description))
            {
                errors.Add($"Invalid file name '{script.FullPath}'. Expected '<number>_<lowercase_snake_case>.sql', e.g. 0001_create_users.sql or 20261203153000_create_users.sql.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(script.Content))
            {
                errors.Add($"Migration '{script.FullPath}' is empty.");
                continue;
            }

            files.Add(new MigrationFile(version, description, script.FileName, script.FullPath, script.Content, MigrationChecksum.Compute(script.Content)));
        }

        foreach (var group in files.GroupBy(f => f.Version).Where(g => g.Count() > 1))
        {
            errors.Add($"Duplicate migration version {group.Key}: {string.Join(", ", group.Select(f => $"'{f.FullPath}'"))}.");
        }

        // The history table has a unique constraint on the description, so a duplicate would fail mid-run.
        foreach (var group in files.GroupBy(f => f.Description, StringComparer.Ordinal).Where(g => g.Select(f => f.Version).Distinct().Count() > 1))
        {
            errors.Add($"Duplicate migration description '{group.Key}': {string.Join(", ", group.Select(f => $"'{f.FullPath}'"))}.");
        }

        if (errors.Count > 0)
        {
            throw new MigrationValidationException(errors);
        }

        return files.OrderBy(f => f.Version).ToList();
    }
}
