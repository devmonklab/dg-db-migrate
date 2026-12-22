using DG.DbMigrate.Core.Execution;
using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Cli.Output;

/// <summary>All human-readable output formatting lives here.</summary>
internal static class ConsoleReport
{
    public const string Usage = """
        DG Database Migration Tool - SQL-first, forward-only database migrations (PostgreSQL).

        Usage: dg-migrate <command> [options]

        Commands:
          init                    Create a minimal dbmigration.json (never overwrites).
          status                  Show applied / pending / problem migrations (read-only).
          validate                Validate files and the database history (read-only).
          validate --files-only   Validate files only; no database connection.
          migrate                 Apply pending migrations, adopt ones already run by hand, check for schema drift.
          migrate --dry-run       Show what would be applied; executes nothing.
          baseline --through <v>  Adopt an existing database: record migrations up to version <v> as already
                                  applied WITHOUT running them. Only on a database with no history.
                                  Add --dry-run to preview.

        Options:
          --config <path>         Configuration file (default: ./dbmigration.json).
          --lock-timeout <s>      Seconds to wait for the migration lock (default 60).
          --command-timeout <s>   Seconds allowed per SQL command (default 300).
          --version               Print the tool version.
          -h, --help              Show this help.

        The database connection string is read from the DG_MIGRATION_CONNECTION_STRING environment variable.

        Exit codes: 0 success, 1 invalid arguments/configuration, 2 validation failed, 3 history integrity
        violation or blocking schema drift, 4 migration failed, 5 lock timeout, 6 connection failed, 7 cancelled, 10 unexpected error.
        """;

    public static void WriteSummary(TextWriter output, MigrationRunResult result)
    {
        var drifts = result.Schema.Drifts;
        foreach (var d in drifts)
        {
            var label = d.Resolved ? "repaired" : d.Blocking ? "BLOCKING" : "warning";
            output.WriteLine($"  drift [{label}] {d.Target}: {d.Detail}");
        }

        var skipped = result.Schema.SkippedReason;
        if (skipped is not null)
        {
            output.WriteLine($"  Schema drift check skipped: {skipped}");
        }

        var total = result.Plan.Entries.Count;
        var applied = total - result.Plan.Pending.Count + result.Applied.Count;
        var unresolved = drifts.Count(d => !d.Resolved);
        var failed = result.Failure is null ? 0 : 1;

        output.WriteLine();
        output.WriteLine($"Total migration files:         {total}");
        output.WriteLine($"Applied migrations:            {applied}");
        output.WriteLine($"Newly executed migrations:     {result.Applied.Count - result.Reconciled}");
        output.WriteLine($"Reconciled migrations:         {result.Reconciled}");
        output.WriteLine($"Pending migrations:            {total - applied - failed}");
        output.WriteLine($"Failed migrations:             {failed}");
        output.WriteLine();
        // An unavailable check must not read as "no drift".
        var n = (int count) => skipped is not null && drifts.Count == 0 ? "not checked" : count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        output.WriteLine($"Schema drifts detected:        {n(drifts.Count)}");
        output.WriteLine($"Schema drifts resolved:        {n(drifts.Count - unresolved)}");
        output.WriteLine($"Unresolved schema drifts:      {n(unresolved)}");
        output.WriteLine();
        output.WriteLine("Result: " + (
            failed > 0 || drifts.Any(d => d is { Resolved: false, Blocking: true }) ? "Failed"
            : unresolved > 0 || skipped is not null || drifts.Any(d => d.DataLoss) ? "Success with warnings"
            : "Success"));
    }

    public static void WritePlan(TextWriter output, MigrationPlan plan)
    {
        if (plan.Entries.Count == 0)
        {
            output.WriteLine("No migrations found.");
            return;
        }

        foreach (var e in plan.Entries)
        {
            output.WriteLine($"  {e.State,-10} {e.Version,16}  {e.Description}{(e.Detail is null ? "" : "  <- " + e.Detail)}");
        }

        var count = (MigrationState s) => plan.Entries.Count(e => e.State == s);
        output.WriteLine($"{count(MigrationState.Applied)} applied, {plan.Pending.Count} pending, {plan.Violations.Count} problem(s).");
    }
}
