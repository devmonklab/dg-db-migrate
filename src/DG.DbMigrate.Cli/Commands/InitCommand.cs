using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Infrastructure.Configuration;

namespace DG.DbMigrate.Cli.Commands;

internal sealed class InitCommand(TextWriter output)
{
    private const string Template = """
        {
          "provider": "postgresql",
          // Folders that contain your .sql migrations, relative to this file. Replace the placeholder.
          "directories": [
            "./path/to/your/sql"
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

        File.WriteAllText(path, Template);

        output.WriteLine($"Created {path}");
        output.WriteLine("Next: set 'directories' to the folders that contain your SQL, set DG_MIGRATION_CONNECTION_STRING, then run 'dg-migrate validate --files-only'.");
        return ExitCodes.Success;
    }
}
