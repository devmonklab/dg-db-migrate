using DG.DbMigrate.Cli.Output;
using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Execution;
using DG.DbMigrate.Core.Validation;

namespace DG.DbMigrate.Cli.Commands;

internal sealed class ValidateCommand(IMigrationSource source, Lazy<MigrationRunner> runner, TextWriter output)
{
    public async Task<int> ExecuteAsync(CliOptions options, CancellationToken cancellationToken)
    {
        if (options.FilesOnly)
        {
            var files = MigrationValidator.Build(await source.LoadAsync(cancellationToken));
            output.WriteLine($"{files.Count} migration file(s) are valid.");
            return ExitCodes.Success;
        }

        var plan = await runner.Value.GetPlanAsync(cancellationToken);
        ConsoleReport.WritePlan(output, plan);
        if (plan.IsBlocked)
        {
            return ExitCodes.IntegrityViolation;
        }

        output.WriteLine("Migration files and database history are consistent.");
        return ExitCodes.Success;
    }
}
