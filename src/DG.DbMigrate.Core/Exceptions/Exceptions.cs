using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Core.Exceptions;

/// <summary>Configuration or arguments are invalid (exit code 1).</summary>
public sealed class InvalidConfigurationException(IReadOnlyList<string> errors)
    : Exception(string.Join(Environment.NewLine, errors))
{
    public InvalidConfigurationException(string error) : this([error]) { }

    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>The migration files themselves are invalid (exit code 2).</summary>
public sealed class MigrationValidationException(IReadOnlyList<string> errors)
    : Exception("Migration validation failed:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>Files and history disagree: modified, missing, out-of-order or invalid migrations (exit code 3).</summary>
public sealed class MigrationIntegrityException(MigrationPlan plan)
    : Exception("Migration history integrity violation(s):" + Environment.NewLine
        + string.Join(Environment.NewLine, plan.Violations.Select(v => $"  - {v.State} {v.Version:D4}_{v.Description}: {v.Detail}")))
{
    public MigrationPlan Plan { get; } = plan;
}

/// <summary>A migration failed and was rolled back (exit code 4).</summary>
public sealed class MigrationExecutionException(MigrationFile migration, Exception inner)
    : Exception($"Migration {migration.FileName} (version {migration.Version}) failed and was rolled back: {inner.Message} [{migration.FullPath}]", inner)
{
    public MigrationFile Migration { get; } = migration;
}

/// <summary>The migration lock could not be acquired in time (exit code 5).</summary>
public sealed class MigrationLockTimeoutException(TimeSpan timeout)
    : Exception($"Could not acquire the migration lock within {timeout.TotalSeconds:0.#}s. Another migration run is probably in progress.");

/// <summary>The database is unreachable, or the session (and therefore the lock) was lost (exit code 6).</summary>
public sealed class DatabaseConnectionException(string message, Exception? inner = null) : Exception(message, inner);
