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
    TimeSpan? CommandTimeout,
    long? Through)
{
    public static readonly string[] Commands = ["init", "status", "validate", "migrate", "baseline"];

    /// <exception cref="InvalidConfigurationException">The arguments are not valid.</exception>
    public static CliOptions Parse(string[] args)
    {
        string? command = null, config = null;
        bool filesOnly = false, dryRun = false, help = false, version = false;
        TimeSpan? lockTimeout = null, commandTimeout = null;
        long? through = null;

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
                case "--through": through = long.TryParse(Value(), out var v) && v > 0 ? v : throw new InvalidConfigurationException("Option '--through' requires a positive whole version number."); break;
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

        if (dryRun && command is not ("migrate" or "baseline"))
        {
            throw new InvalidConfigurationException("--dry-run is only valid with 'migrate' or 'baseline'.");
        }

        if (command == "baseline" && through is null)
        {
            throw new InvalidConfigurationException("'baseline' requires --through <version>: the last migration version that is already applied in the database.");
        }

        if (through is not null && command != "baseline")
        {
            throw new InvalidConfigurationException("--through is only valid with 'baseline'.");
        }

        return new CliOptions(command, config, filesOnly, dryRun, help, version, lockTimeout, commandTimeout, through);
    }

    private static TimeSpan Seconds(string option, string value)
        => int.TryParse(value, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : throw new InvalidConfigurationException($"Option '{option}' requires a positive whole number of seconds, got '{value}'.");
}
