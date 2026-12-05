using DG.DbMigrate.Cli.Output;
using DG.DbMigrate.Core.Execution;

namespace DG.DbMigrate.Cli.Commands;

internal sealed class StatusCommand(MigrationRunner runner, TextWriter output)
{
    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        var plan = await runner.GetPlanAsync(cancellationToken);
        ConsoleReport.WritePlan(output, plan);
        return plan.IsBlocked ? ExitCodes.IntegrityViolation : ExitCodes.Success;
    }
}
