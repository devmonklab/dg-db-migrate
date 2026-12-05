using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Infrastructure.FileSystem;

/// <summary>
/// Reads <c>*.sql</c> files that sit directly inside the configured directories (no recursion).
/// Contains no database logic, parsing or validation.
/// </summary>
public sealed class FileSystemMigrationSource(IReadOnlyList<string> directories) : IMigrationSource
{
    public async Task<IReadOnlyList<RawMigrationScript>> LoadAsync(CancellationToken cancellationToken)
    {
        var scripts = new List<RawMigrationScript>();
        foreach (var directory in directories)
        {
            // Enumerate everything and filter ourselves: the "*.sql" pattern also matches ".sqlx"-style extensions on Windows.
            foreach (var path in Directory.EnumerateFiles(directory).Where(p => p.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)))
            {
                var content = await File.ReadAllTextAsync(path, cancellationToken);
                scripts.Add(new RawMigrationScript(path, Path.GetFileName(path), content));
            }
        }

        return scripts;
    }
}
