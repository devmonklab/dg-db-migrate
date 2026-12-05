using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Core.Abstractions;

/// <summary>A database provider. Opens sessions; one session is one physical connection.</summary>
public interface IMigrationDatabase
{
    Task<IMigrationSession> OpenSessionAsync(CancellationToken cancellationToken);
}

/// <summary>
/// One physical database session. The migration lock, history reads and migration execution all use
/// this same session. Disposing the session releases the lock and closes the connection.
/// </summary>
public interface IMigrationSession : IAsyncDisposable
{
    /// <summary>
    /// Reads the history without modifying the database. Returns an empty list when the history table
    /// does not exist yet. Safe to call without holding the lock (read-only commands).
    /// </summary>
    Task<IReadOnlyList<AppliedMigration>> GetHistoryAsync(CancellationToken cancellationToken);

    /// <summary>Acquires the database-scoped migration lock, waiting up to <paramref name="timeout"/>.</summary>
    /// <exception cref="Exceptions.MigrationLockTimeoutException">The lock could not be acquired in time.</exception>
    Task AcquireLockAsync(TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Creates the history table if needed. Requires the lock.</summary>
    Task EnsureHistoryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Executes the migration and records it in history atomically (one transaction where the provider
    /// supports it). Requires the lock. Throws <see cref="Exceptions.MigrationExecutionException"/> on failure.
    /// </summary>
    Task ApplyAsync(MigrationFile migration, CancellationToken cancellationToken);

    /// <summary>
    /// Records the migrations as already applied WITHOUT executing their SQL, all in one transaction (all or none).
    /// Requires the lock and an existing history table. Used to adopt a database that already contains their effects.
    /// </summary>
    Task BaselineAsync(IReadOnlyList<MigrationFile> migrations, CancellationToken cancellationToken);
}
