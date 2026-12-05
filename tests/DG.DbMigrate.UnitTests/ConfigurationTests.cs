using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Infrastructure.Configuration;
using DG.DbMigrate.Infrastructure.FileSystem;
using DG.DbMigrate.Core.Validation;

namespace DG.DbMigrate.UnitTests;

public class ConfigurationTests
{
    private static InvalidConfigurationException Fails(TestData.TempDir t, string json)
    {
        t.Write("dbmigration.json", json);
        return Assert.Throws<InvalidConfigurationException>(() => ConfigurationLoader.Load(null, t.Path));
    }

    [Fact]
    public void Resolves_relative_paths_against_the_config_file_not_the_working_directory()
    {
        using var t = new TestData.TempDir();
        t.Sub("src/Identity/Database");
        t.Sub("Shared/SQL");
        var abs = t.Sub("absolute");
        t.Write("cfg/dbmigration.json", $$"""{ "provider": "PostgreSQL", "directories": ["../src/Identity/Database", "../Shared/SQL/", {{System.Text.Json.JsonSerializer.Serialize(abs)}}] }""");

        var settings = ConfigurationLoader.Load("cfg/dbmigration.json", t.Path);
        Assert.Equal("postgresql", settings.Provider);
        Assert.Equal(
            [Path.Combine(t.Path, "src", "Identity", "Database"), Path.Combine(t.Path, "Shared", "SQL"), abs],
            settings.Directories);
    }

    [Fact]
    public void Missing_config_file_is_a_clear_error()
    {
        using var t = new TestData.TempDir();
        var ex = Assert.Throws<InvalidConfigurationException>(() => ConfigurationLoader.Load(null, t.Path));
        Assert.Contains("dg-migrate init", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_directory_fails_and_names_the_path()
    {
        using var t = new TestData.TempDir();
        var ex = Fails(t, """{ "provider": "postgresql", "directories": ["./nope"] }""");
        Assert.Contains(Path.Combine(t.Path, "nope"), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_directory_references_are_rejected_even_when_spelled_differently()
    {
        using var t = new TestData.TempDir();
        t.Sub("sql");
        var ex = Fails(t, """{ "provider": "postgresql", "directories": ["./sql", "sql/", "./x/../sql"] }""");
        Assert.Contains("more than once", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unsupported_provider_is_rejected()
    {
        using var t = new TestData.TempDir();
        t.Sub("sql");
        Assert.Contains("Unsupported provider 'sqlserver'", Fails(t, """{ "provider": "sqlserver", "directories": ["./sql"] }""").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_keys_including_connection_strings_are_rejected()
    {
        using var t = new TestData.TempDir();
        t.Sub("m");
        var ex = Fails(t, """{ "provider": "postgresql", "directories": ["./m"], "connectionString": "Host=x;Password=secret" }""");
        Assert.Contains("DG_MIGRATION_CONNECTION_STRING", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Timeouts_are_configurable_and_validated()
    {
        using var t = new TestData.TempDir();
        t.Sub("m");
        t.Write("dbmigration.json", """{ "provider": "postgresql", "directories": ["./m"], "lockTimeoutSeconds": 5, "commandTimeoutSeconds": 9 }""");
        var s = ConfigurationLoader.Load(null, t.Path);
        Assert.Equal((TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(9)), (s.LockTimeout, s.CommandTimeout));
        Fails(t, """{ "provider": "postgresql", "directories": ["./m"], "lockTimeoutSeconds": 0 }""");
    }

    [Fact]
    public async Task Source_reads_only_direct_sql_files_from_every_directory_in_any_layout()
    {
        using var t = new TestData.TempDir();
        t.Write("a/0001_x.sql", "SELECT 1;");
        t.Write("a/readme.md", "ignore");
        t.Write("a/nested/0002_nested.sql", "SELECT 2;");
        t.Write("b/very/deep/sql/0003_y.SQL", "SELECT 3;");
        var source = new FileSystemMigrationSource([Path.Combine(t.Path, "a"), Path.Combine(t.Path, "b", "very", "deep", "sql")]);

        var files = MigrationValidator.Build(await source.LoadAsync(default));
        Assert.Equal([1L, 3L], files.Select(f => f.Version));
    }
}
