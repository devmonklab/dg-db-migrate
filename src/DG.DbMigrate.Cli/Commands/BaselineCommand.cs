using DG.DbMigrate.Core.Execution;

namespace DG.DbMigrate.Cli.Commands;

internal sealed class BaselineCommand(MigrationRunner runner, TextWriter output)
{
    public async Task<int> ExecuteAsync(CliOptions options, CancellationToken cancellationToken)
    {
        var result = await runner.BaselineAsync(options.Through!.Value, options.DryRun, cancellationToken);

        output.WriteLine(result.DryRun
            ? $"Dry run: {result.Recorded.Count} migration(s) would be recorded as already applied (their SQL is NOT executed):"
            : $"Recorded {result.Recorded.Count} migration(s) as already applied (their SQL was NOT executed):");
        foreach (var migration in result.Recorded)
        {
            output.WriteLine($"  {migration.Version,-16} {migration.Description}");
        }

        if (!result.DryRun)
        {
            output.WriteLine("Next: 'status' shows what is pending; 'migrate' runs only migrations newer than the baseline.");
        }

        return ExitCodes.Success;
    }
}
