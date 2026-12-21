using DG.DbMigrate.Cli.Output;
using DG.DbMigrate.Core.Execution;

namespace DG.DbMigrate.Cli.Commands;

internal sealed class MigrateCommand(MigrationRunner runner, TextWriter output)
{
    public async Task<int> ExecuteAsync(CliOptions options, CancellationToken cancellationToken)
    {
        var result = await runner.MigrateAsync(options.DryRun, cancellationToken);

        if (result.DryRun)
        {
            ConsoleReport.WritePlan(output, result.Plan);
            if (result.Plan.IsBlocked)
            {
                return ExitCodes.IntegrityViolation;
            }

            output.WriteLine($"Dry run: {result.Plan.Pending.Count} migration(s) would be applied. Nothing was executed or changed.");
            return ExitCodes.Success;
        }

        if (result.Failure is null)
        {
            output.WriteLine(result.Applied.Count == 0
                ? "Database is up to date."
                : $"Applied {result.Applied.Count} migration(s).");
        }

        ConsoleReport.WriteSummary(output, result);

        // CliHost prints the error and picks the exit code, as for any failed migration.
        if (result.Failure is not null)
        {
            throw result.Failure;
        }

        return result.Schema.Drifts.Any(d => d is { Resolved: false, Blocking: true })
            ? ExitCodes.IntegrityViolation
            : ExitCodes.Success;
    }
}
