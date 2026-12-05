using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Models;
using DG.DbMigrate.Core.Planning;
using DG.DbMigrate.Core.Validation;
using Microsoft.Extensions.Logging;

namespace DG.DbMigrate.Core.Execution;

public sealed record MigrationRunResult(MigrationPlan Plan, IReadOnlyList<MigrationFile> Applied, bool DryRun);

public sealed record BaselineResult(IReadOnlyList<MigrationFile> Recorded, bool DryRun);

/// <summary>
/// Orchestrates discovery, validation, planning, locking and execution. Knows nothing about file
/// systems, SQL dialects or console output.
/// </summary>
public sealed class MigrationRunner(
    IMigrationSource source,
    IMigrationDatabase database,
    TimeSpan lockTimeout,
    ILogger<MigrationRunner> logger)
{
    /// <summary>Discovers and validates migration files. Does not touch the database.</summary>
    public async Task<IReadOnlyList<MigrationFile>> LoadMigrationsAsync(CancellationToken cancellationToken)
        => MigrationValidator.Build(await source.LoadAsync(cancellationToken));

    /// <summary>Read-only: compares files with the current history. Never locks, never writes.</summary>
    public async Task<MigrationPlan> GetPlanAsync(CancellationToken cancellationToken)
    {
        var files = await LoadMigrationsAsync(cancellationToken);
        await using var session = await database.OpenSessionAsync(cancellationToken);
        return MigrationPlanner.Create(files, await session.GetHistoryAsync(cancellationToken));
    }

    public async Task<MigrationRunResult> MigrateAsync(bool dryRun, CancellationToken cancellationToken)
    {
        if (dryRun)
        {
            // Observed state only; a later real run re-plans after taking the lock.
            return new MigrationRunResult(await GetPlanAsync(cancellationToken), [], DryRun: true);
        }

        var files = await LoadMigrationsAsync(cancellationToken);
        await using var session = await database.OpenSessionAsync(cancellationToken);

        await session.AcquireLockAsync(lockTimeout, cancellationToken);
        await session.EnsureHistoryAsync(cancellationToken);

        // Plan only after the lock is held, so the history cannot change underneath us.
        var plan = MigrationPlanner.Create(files, await session.GetHistoryAsync(cancellationToken));
        if (plan.IsBlocked)
        {
            throw new MigrationIntegrityException(plan);
        }

        var applied = new List<MigrationFile>();
        foreach (var migration in plan.Pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogInformation("Applying {File} ...", migration.FileName);
            await session.ApplyAsync(migration, cancellationToken);
            applied.Add(migration);
            logger.LogInformation("Applied {File}.", migration.FileName);
        }

        return new MigrationRunResult(plan, applied, DryRun: false);
    }

    /// <summary>
    /// Adopts a database that already contains the effects of the migrations up to and including
    /// <paramref name="through"/>: records them as applied without running them. Only allowed while the history is
    /// empty, so it can never overwrite or reinterpret history written by real runs. Later files run normally.
    /// </summary>
    public async Task<BaselineResult> BaselineAsync(long through, bool dryRun, CancellationToken cancellationToken)
    {
        var files = await LoadMigrationsAsync(cancellationToken);
        var toRecord = files.Where(f => f.Version <= through).ToList();
        if (toRecord.Count == 0)
        {
            throw new InvalidConfigurationException($"No migration file has a version up to {through}; nothing to baseline.");
        }

        await using var session = await database.OpenSessionAsync(cancellationToken);

        if (!dryRun)
        {
            await session.AcquireLockAsync(lockTimeout, cancellationToken);
            await session.EnsureHistoryAsync(cancellationToken);
        }

        // Read after the lock (real run) so the emptiness check cannot race another runner.
        var history = await session.GetHistoryAsync(cancellationToken);
        if (history.Count > 0)
        {
            throw new InvalidConfigurationException(
                $"Baseline refused: the history already has {history.Count} record(s). Baseline is only for a database that has never been migrated by this tool.");
        }

        if (!dryRun)
        {
            await session.BaselineAsync(toRecord, cancellationToken);
        }

        return new BaselineResult(toRecord, dryRun);
    }
}
