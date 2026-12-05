using DG.DbMigrate.Cli.Commands;
using DG.DbMigrate.Core;
using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Execution;
using DG.DbMigrate.Infrastructure.Configuration;
using DG.DbMigrate.Infrastructure.FileSystem;
using DG.DbMigrate.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DG.DbMigrate.Cli;

/// <summary>Composition root: the only place that knows concrete providers.</summary>
internal static class DependencyInjection
{
    public static ServiceProvider Build(MigrationSettings settings, Func<string, string?> getEnvironmentVariable, TextWriter output)
    {
        var services = new ServiceCollection();

        services.AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
        services.AddSingleton(output);
        services.AddSingleton<IMigrationSource>(new FileSystemMigrationSource(settings.Directories));

        // Created lazily so 'validate --files-only' works without a connection string.
        services.AddSingleton<IMigrationDatabase>(_ => CreateDatabase(settings, getEnvironmentVariable));
        services.AddSingleton(sp => new MigrationRunner(
            sp.GetRequiredService<IMigrationSource>(),
            sp.GetRequiredService<IMigrationDatabase>(),
            settings.LockTimeout,
            sp.GetRequiredService<ILogger<MigrationRunner>>()));
        services.AddSingleton(sp => new Lazy<MigrationRunner>(sp.GetRequiredService<MigrationRunner>));

        services.AddTransient<StatusCommand>();
        services.AddTransient<ValidateCommand>();
        services.AddTransient<MigrateCommand>();
        services.AddTransient<BaselineCommand>();

        return services.BuildServiceProvider();
    }

    private static IMigrationDatabase CreateDatabase(MigrationSettings settings, Func<string, string?> env)
    {
        var connectionString = env(MigrationSettings.ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidConfigurationException($"Environment variable {MigrationSettings.ConnectionStringVariable} is not set.");
        }

        return settings.Provider switch
        {
            ProviderNames.PostgreSql => new PostgreSqlMigrationDatabase(connectionString, settings.CommandTimeout),
            _ => throw new InvalidConfigurationException($"Unsupported provider '{settings.Provider}'."),
        };
    }
}
