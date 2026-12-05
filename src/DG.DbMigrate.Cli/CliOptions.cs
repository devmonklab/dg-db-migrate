using DG.DbMigrate.Core.Exceptions;

namespace DG.DbMigrate.Cli;

internal sealed record CliOptions(
    string? Command,
    string? ConfigPath,
    bool FilesOnly,
    bool DryRun,
    bool Help,
    bool Version,
    TimeSpan? LockTimeout,
    TimeSpan? CommandTimeout)
{
    public static readonly string[] Commands = ["init", "status", "validate", "migrate"];

    /// <exception cref="InvalidConfigurationException">The arguments are not valid.</exception>
    public static CliOptions Parse(string[] args)
    {
        string? command = null, config = null;
        bool filesOnly = false, dryRun = false, help = false, version = false;
        TimeSpan? lockTimeout = null, commandTimeout = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? inline = null;
            var eq = arg.StartsWith("--", StringComparison.Ordinal) ? arg.IndexOf('=', StringComparison.Ordinal) : -1;
            if (eq > 0)
            {
                (arg, inline) = (arg[..eq], arg[(eq + 1)..]);
            }

            string Value() => inline ?? (i + 1 < args.Length ? args[++i] : throw new InvalidConfigurationException($"Option '{arg}' requires a value."));

            switch (arg)
            {
                case "--help" or "-h" or "-?": help = true; break;
                case "--version": version = true; break;
                case "--config": config = Value(); break;
                case "--files-only": filesOnly = true; break;
                case "--dry-run": dryRun = true; break;
                case "--lock-timeout": lockTimeout = Seconds(arg, Value()); break;
                case "--command-timeout": commandTimeout = Seconds(arg, Value()); break;
                case var _ when arg.StartsWith('-'):
                    throw new InvalidConfigurationException($"Unknown option '{arg}'. Run 'dg-migrate --help'.");
                default:
                    if (command is not null)
                    {
                        throw new InvalidConfigurationException($"Unexpected argument '{arg}'. Run 'dg-migrate --help'.");
                    }

                    command = arg;
                    break;
            }
        }

        if (command is not null && !Commands.Contains(command))
        {
            throw new InvalidConfigurationException($"Unknown command '{command}'. Commands: {string.Join(", ", Commands)}.");
        }

        if (filesOnly && command != "validate")
        {
            throw new InvalidConfigurationException("--files-only is only valid with 'validate'.");
        }

        if (dryRun && command != "migrate")
        {
            throw new InvalidConfigurationException("--dry-run is only valid with 'migrate'.");
        }

        return new CliOptions(command, config, filesOnly, dryRun, help, version, lockTimeout, commandTimeout);
    }

    private static TimeSpan Seconds(string option, string value)
        => int.TryParse(value, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : throw new InvalidConfigurationException($"Option '{option}' requires a positive whole number of seconds, got '{value}'.");
}
