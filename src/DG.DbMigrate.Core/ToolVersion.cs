using System.Reflection;

namespace DG.DbMigrate.Core;

/// <summary>The tool version. Single source of truth: <c>VersionPrefix</c> in Directory.Build.props.</summary>
public static class ToolVersion
{
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        var info = typeof(ToolVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var plus = info?.IndexOf('+', StringComparison.Ordinal) ?? -1;
        return string.IsNullOrWhiteSpace(info) ? "0.0.0" : plus >= 0 ? info[..plus] : info;
    }
}
