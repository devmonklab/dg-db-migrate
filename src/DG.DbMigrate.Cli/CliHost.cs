using DG.DbMigrate.Cli.Commands;
using DG.DbMigrate.Cli.Output;
using DG.DbMigrate.Core;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DG.DbMigrate.Cli;

internal static class CliHost
{
    public static async Task<int> RunAsync(
        string[] args, TextWriter output, TextWriter error, Func<string, string?> getEnvironmentVariable, string workingDirectory, CancellationToken cancellationToken)
    {
        try
        {
            var options = CliOptions.Parse(args);

            if (options.Version)
            {
                output.WriteLine(ToolVersion.Current);
                return ExitCodes.Success;
            }

            if (options.Help || options.Command is null)
            {
                (options.Command is null && !options.Help ? error : output).WriteLine(ConsoleReport.Usage);
                return options.Command is null && !options.Help ? ExitCodes.InvalidArguments : ExitCodes.Success;
            }

            if (options.Command == "init")
            {
                return new InitCommand(output).Execute(options, workingDirectory);
            }

            var settings = ConfigurationLoader.Load(options.ConfigPath, workingDirectory);
            settings = settings with
            {
                LockTimeout = options.LockTimeout ?? settings.LockTimeout,
                CommandTimeout = options.CommandTimeout ?? settings.CommandTimeout,
            };

            await using var services = DependencyInjection.Build(settings, getEnvironmentVariable, output);
            return options.Command switch
            {
                "status" => await services.GetRequiredService<StatusCommand>().ExecuteAsync(cancellationToken),
                "validate" => await services.GetRequiredService<ValidateCommand>().ExecuteAsync(options, cancellationToken),
                "baseline" => await services.GetRequiredService<BaselineCommand>().ExecuteAsync(options, cancellationToken),
                _ => await services.GetRequiredService<MigrateCommand>().ExecuteAsync(options, cancellationToken),
            };
        }
        catch (Exception ex)
        {
            var code = ExitCodes.For(ex);
            var message = ex is OperationCanceledException ? "Operation cancelled." : Redact(ex.Message, getEnvironmentVariable);
            error.WriteLine(code == ExitCodes.Unexpected ? $"Unexpected error ({ex.GetType().Name}): {message}" : message);
            return code;
        }
    }

    /// <summary>Defence in depth: never print the connection string or its password, whatever an exception contains.</summary>
    private static string Redact(string message, Func<string, string?> env)
    {
        var connectionString = env(MigrationSettings.ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return message;
        }

        message = message.Replace(connectionString, "***", StringComparison.Ordinal);
        foreach (var part in connectionString.Split(';'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("password", StringComparison.OrdinalIgnoreCase) && kv[1].Length > 0)
            {
                message = message.Replace(kv[1], "***", StringComparison.Ordinal);
            }
        }

        return message;
    }
}
