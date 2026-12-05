using DG.DbMigrate.Cli;
using DG.DbMigrate.Core;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.Cli.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dgm-cli-" + Guid.NewGuid().ToString("N"));

    public CliTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<(int Code, string Out, string Err)> RunAsync(string[] args, string? connectionString = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await CliHost.RunAsync(args, output, error, n => n == "DG_MIGRATION_CONNECTION_STRING" ? connectionString : null, _dir, CancellationToken.None);
        return (code, output.ToString(), error.ToString());
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void Parses_commands_and_options()
    {
        var o = CliOptions.Parse(["migrate", "--dry-run", "--config=x/dbmigration.json", "--lock-timeout", "7", "--command-timeout", "9"]);
        Assert.Equal(("migrate", true, "x/dbmigration.json"), (o.Command, o.DryRun, o.ConfigPath));
        Assert.Equal((TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(9)), (o.LockTimeout, o.CommandTimeout));
        Assert.True(CliOptions.Parse(["validate", "--files-only"]).FilesOnly);
        var b = CliOptions.Parse(["baseline", "--through=20261203090000", "--dry-run"]);
        Assert.Equal(("baseline", 20261203090000L, true), (b.Command, b.Through, b.DryRun));
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("migrate", "extra")]
    [InlineData("migrate", "--nope")]
    [InlineData("status", "--dry-run")]
    [InlineData("migrate", "--files-only")]
    [InlineData("migrate", "--config")]
    [InlineData("migrate", "--lock-timeout", "abc")]
    [InlineData("migrate", "--lock-timeout", "0")]
    [InlineData("baseline")]
    [InlineData("baseline", "--through", "abc")]
    [InlineData("baseline", "--through", "0")]
    [InlineData("migrate", "--through", "5")]
    public void Rejects_bad_arguments(params string[] args) => Assert.Throws<InvalidConfigurationException>(() => CliOptions.Parse(args));

    [Fact]
    public void Exceptions_map_to_the_documented_exit_codes()
    {
        var file = new MigrationFile(1, "a", "0001_a.sql", "/m/0001_a.sql", "x", "c");
        var plan = new MigrationPlan([], []);
        Assert.Equal(1, ExitCodes.For(new InvalidConfigurationException("x")));
        Assert.Equal(2, ExitCodes.For(new MigrationValidationException(["x"])));
        Assert.Equal(3, ExitCodes.For(new MigrationIntegrityException(plan)));
        Assert.Equal(4, ExitCodes.For(new MigrationExecutionException(file, new InvalidOperationException())));
        Assert.Equal(5, ExitCodes.For(new MigrationLockTimeoutException(TimeSpan.FromSeconds(1))));
        Assert.Equal(6, ExitCodes.For(new DatabaseConnectionException("x")));
        Assert.Equal(7, ExitCodes.For(new OperationCanceledException()));
        Assert.Equal(7, ExitCodes.For(new TaskCanceledException()));
        Assert.Equal(10, ExitCodes.For(new InvalidOperationException()));
    }

    [Fact]
    public async Task Version_prints_the_assembly_version()
    {
        var r = await RunAsync(["--version"]);
        Assert.Equal((0, ToolVersion.Current + Environment.NewLine), (r.Code, r.Out));
        Assert.Matches(@"^\d+\.\d+\.\d+", ToolVersion.Current);
    }

    [Fact]
    public async Task Help_succeeds_and_no_arguments_is_a_usage_error()
    {
        var help = await RunAsync(["--help"]);
        Assert.Equal(0, help.Code);
        Assert.Contains("migrate --dry-run", help.Out, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync([])).Code);
    }

    [Fact]
    public async Task Init_creates_a_credential_free_config_and_never_overwrites()
    {
        var first = await RunAsync(["init"]);
        Assert.Equal(0, first.Code);
        var text = File.ReadAllText(Path.Combine(_dir, "dbmigration.json"));
        Assert.Contains("\"provider\": \"postgresql\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(_dir, "database")), "init must not create folders; the developer chooses where the SQL lives");

        File.WriteAllText(Path.Combine(_dir, "dbmigration.json"), "{ keep }");
        var second = await RunAsync(["init"]);
        Assert.Equal(1, second.Code);
        Assert.Equal("{ keep }", File.ReadAllText(Path.Combine(_dir, "dbmigration.json")));
    }

    [Fact]
    public async Task Files_only_validation_works_across_directories_without_a_connection_string()
    {
        Write("dbmigration.json", """{ "provider": "postgresql", "directories": ["./a/sql", "./b"] }""");
        Write("a/sql/0001_x.sql", "SELECT 1;");
        Write("b/20261203153000_y.sql", "SELECT 2;");

        var r = await RunAsync(["validate", "--files-only"]);
        Assert.Equal(0, r.Code);
        Assert.Contains("2 migration file(s) are valid", r.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_only_validation_reports_duplicate_versions_across_directories_with_exit_2()
    {
        Write("dbmigration.json", """{ "provider": "postgresql", "directories": ["./a", "./b"] }""");
        Write("a/0001_x.sql", "SELECT 1;");
        Write("b/1_y.sql", "SELECT 2;");

        var r = await RunAsync(["validate", "--files-only"]);
        Assert.Equal(2, r.Code);
        Assert.Contains("Duplicate migration version 1", r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Database_commands_without_a_connection_string_exit_1_with_a_helpful_message()
    {
        Write("dbmigration.json", """{ "provider": "postgresql", "directories": ["./a"] }""");
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        foreach (var command in new[] { "status", "migrate", "validate" })
        {
            var r = await RunAsync([command]);
            Assert.Equal(1, r.Code);
            Assert.Contains("DG_MIGRATION_CONNECTION_STRING", r.Err, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Unsupported_provider_and_missing_directory_exit_1()
    {
        Write("dbmigration.json", """{ "provider": "oracle", "directories": ["./missing"] }""");
        var r = await RunAsync(["validate", "--files-only"]);
        Assert.Equal(1, r.Code);
        Assert.Contains("Unsupported provider 'oracle'", r.Err, StringComparison.Ordinal);
        Assert.Contains("does not exist", r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_connection_string_is_reported_without_echoing_it()
    {
        Write("dbmigration.json", """{ "provider": "postgresql", "directories": ["./a"] }""");
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        var r = await RunAsync(["status"], "this is not a connection string; Password=hunter2");
        Assert.Equal(1, r.Code);
        Assert.DoesNotContain("hunter2", r.Err, StringComparison.Ordinal);
    }
}
