using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Infrastructure.Configuration;

namespace DG.DbMigrate.Cli.Commands;

internal sealed class InitCommand(TextWriter output)
{
    private const string Template = """
        {
          "provider": "postgresql",
          "directories": [
            "./database/migrations"
          ]
        }

        """;

    public int Execute(CliOptions options, string workingDirectory)
    {
        var path = Path.GetFullPath(options.ConfigPath ?? ConfigurationLoader.DefaultFileName, workingDirectory);
        if (File.Exists(path))
        {
            throw new InvalidConfigurationException($"'{path}' already exists; init never overwrites an existing configuration.");
        }

        var configDirectory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(Path.Combine(configDirectory, "database", "migrations"));
        File.WriteAllText(path, Template);

        output.WriteLine($"Created {path}");
        output.WriteLine("Next: edit 'directories' if needed, set DG_MIGRATION_CONNECTION_STRING, then run 'dg-migrate validate --files-only'.");
        return ExitCodes.Success;
    }
}
