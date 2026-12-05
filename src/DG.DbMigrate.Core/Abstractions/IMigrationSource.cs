using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Core.Abstractions;

/// <summary>Reads SQL files from wherever migrations are kept. Performs no parsing or validation.</summary>
public interface IMigrationSource
{
    Task<IReadOnlyList<RawMigrationScript>> LoadAsync(CancellationToken cancellationToken);
}
