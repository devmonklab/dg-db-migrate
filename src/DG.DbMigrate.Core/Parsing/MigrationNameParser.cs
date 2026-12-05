using System.Globalization;
using System.Text.RegularExpressions;

namespace DG.DbMigrate.Core.Parsing;

/// <summary>
/// Parses migration file names of the form <c>{version}_{description}.sql</c>, where the version is
/// a plain number (<c>0001</c>, <c>20261203153000</c>) and the description is lowercase snake_case.
/// </summary>
public static partial class MigrationNameParser
{
    [GeneratedRegex(@"^(?<version>\d{1,18})_(?<description>[a-z][a-z0-9_]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    /// <summary>Parses a file name without its extension. Versions are compared numerically, so 0001 and 1 are the same version.</summary>
    public static bool TryParse(string? fileNameWithoutExtension, out long version, out string description)
    {
        version = 0;
        description = string.Empty;

        if (string.IsNullOrWhiteSpace(fileNameWithoutExtension))
        {
            return false;
        }

        var match = NameRegex().Match(fileNameWithoutExtension);
        if (!match.Success
            || !long.TryParse(match.Groups["version"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out version))
        {
            return false;
        }

        description = match.Groups["description"].Value;
        return true;
    }
}
