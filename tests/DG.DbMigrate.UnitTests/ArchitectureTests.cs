using DG.DbMigrate.Core.Execution;

namespace DG.DbMigrate.UnitTests;

public class ArchitectureTests
{
    [Fact]
    public void Core_depends_on_no_provider_infrastructure_or_cli()
    {
        var references = typeof(MigrationRunner).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.DoesNotContain(references, r => r.StartsWith("Npgsql", StringComparison.Ordinal)
            || r.Contains("Infrastructure", StringComparison.Ordinal)
            || r.Contains("PostgreSql", StringComparison.Ordinal)
            || r.EndsWith(".Cli", StringComparison.Ordinal));
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_a_provider()
    {
        var infrastructure = typeof(DG.DbMigrate.Infrastructure.Configuration.ConfigurationLoader).Assembly;
        Assert.DoesNotContain(infrastructure.GetReferencedAssemblies(), a => a.Name!.Contains("Npgsql", StringComparison.Ordinal) || a.Name.Contains("PostgreSql", StringComparison.Ordinal));
    }
}
