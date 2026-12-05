using System.Text.Json;
using DG.DbMigrate.Core;
using DG.DbMigrate.Core.Exceptions;

namespace DG.DbMigrate.Infrastructure.Configuration;

/// <summary>
/// Loads <c>dbmigration.json</c>. Any unknown key is rejected (this catches typos and credentials pasted into the file).
/// </summary>
public static class ConfigurationLoader
{
    public const string DefaultFileName = "dbmigration.json";

    private static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <param name="explicitPath">Value of <c>--config</c>, or null to use ./dbmigration.json in <paramref name="workingDirectory"/>.</param>
    public static MigrationSettings Load(string? explicitPath, string workingDirectory)
    {
        var configPath = Path.GetFullPath(explicitPath ?? DefaultFileName, workingDirectory);
        if (!File.Exists(configPath))
        {
            throw new InvalidConfigurationException(explicitPath is null
                ? $"Configuration file '{configPath}' was not found. Run 'dg-migrate init' to create one, or pass --config <path>."
                : $"Configuration file '{configPath}' (from --config) was not found.");
        }

        JsonElement root;
        try
        {
            root = JsonDocument.Parse(File.ReadAllText(configPath), JsonOptions).RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new InvalidConfigurationException($"'{configPath}' is not valid JSON: {ex.Message}");
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidConfigurationException($"'{configPath}' must contain a JSON object.");
        }

        var errors = new List<string>();
        var props = root.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);

        Reject(props, ["provider", "directories", "lockTimeoutSeconds", "commandTimeoutSeconds"], errors);
        var provider = props.TryGetValue("provider", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var rawDirectories = props.TryGetValue("directories", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "").ToList()
            : [];
        var lockTimeout = ReadSeconds(props, "lockTimeoutSeconds", MigrationSettings.DefaultLockTimeout, errors);
        var commandTimeout = ReadSeconds(props, "commandTimeoutSeconds", MigrationSettings.DefaultCommandTimeout, errors);

        if (!ProviderNames.TryNormalize(provider, out var normalizedProvider))
        {
            errors.Add(string.IsNullOrWhiteSpace(provider)
                ? $"'provider' is required. Supported providers: {string.Join(", ", ProviderNames.Supported)}."
                : $"Unsupported provider '{provider}'. Supported providers: {string.Join(", ", ProviderNames.Supported)}.");
        }

        var directories = ResolveDirectories(rawDirectories, Path.GetDirectoryName(configPath)!, errors);

        if (errors.Count > 0)
        {
            throw new InvalidConfigurationException(errors.Select(e => $"{configPath}: {e}").ToList());
        }

        return new MigrationSettings(configPath, normalizedProvider, directories, lockTimeout, commandTimeout);
    }

    private static List<string> ResolveDirectories(List<string> raw, string baseDirectory, List<string> errors)
    {
        if (raw.Count == 0)
        {
            errors.Add("'directories' must list at least one migration directory.");
            return [];
        }

        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var resolved = new List<string>();

        foreach (var entry in raw)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                errors.Add("'directories' contains an empty entry.");
                continue;
            }

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry, baseDirectory));
            if (!seen.Add(full))
            {
                errors.Add($"Directory '{full}' is configured more than once.");
            }
            else if (!Directory.Exists(full))
            {
                errors.Add($"Migration directory '{full}' does not exist (configured as '{entry}', relative paths resolve against the configuration file).");
            }
            else
            {
                resolved.Add(full);
            }
        }

        return resolved;
    }

    private static void Reject(Dictionary<string, JsonElement> props, string[] allowed, List<string> errors)
    {
        foreach (var name in props.Keys.Where(k => !allowed.Contains(k, StringComparer.OrdinalIgnoreCase)))
        {
            errors.Add($"Unknown setting '{name}'. Allowed: {string.Join(", ", allowed)}. (Connection strings belong in {MigrationSettings.ConnectionStringVariable}, never in this file.)");
        }
    }

    private static TimeSpan ReadSeconds(Dictionary<string, JsonElement> props, string key, TimeSpan fallback, List<string> errors)
    {
        if (!props.TryGetValue(key, out var value))
        {
            return fallback;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var seconds) && seconds > 0)
        {
            return TimeSpan.FromSeconds(seconds);
        }

        errors.Add($"'{key}' must be a positive whole number of seconds.");
        return fallback;
    }
}
