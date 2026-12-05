using System.Security.Cryptography;
using System.Text;
using DG.DbMigrate.PostgreSql;
using Npgsql;

namespace DG.DbMigrate.IntegrationTests;

[Collection("postgres")]
public sealed class MigrationTests(PostgresFixture pg)
{
    private async Task<Workspace> NewAsync(params string[] dirs) => new(await pg.CreateDatabaseAsync(), dirs);

    [Fact]
    public async Task Fresh_database_multiple_directories_applies_in_numeric_order_across_directories()
    {
        using var w = await NewAsync("src/Identity/Database", "src/Ticketing/Persistence/Scripts");
        w.Add("src/Identity/Database/0001_create_users.sql", "CREATE TABLE users (id int PRIMARY KEY);");
        w.Add("src/Ticketing/Persistence/Scripts/20261203153000_create_tickets.sql",
            "CREATE TABLE tickets (id int PRIMARY KEY, user_id int REFERENCES users(id));");
        w.Add("src/Identity/Database/0002_add_email.sql", "ALTER TABLE users ADD COLUMN email text;");

        var (code, _, err) = await w.RunAsync("migrate");

        Assert.True(code == 0, err);
        Assert.Equal(3, await w.HistoryCountAsync());
        Assert.Equal(
            "create_users,add_email,create_tickets",
            string.Join(',', await ReadNamesAsync(w)));
    }

    private static async Task<List<string>> ReadNamesAsync(Workspace w)
    {
        await using var c = new NpgsqlConnection(w.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT migration_name FROM db_migrations ORDER BY id", c);
        await using var r = await cmd.ExecuteReaderAsync();
        var names = new List<string>();
        while (await r.ReadAsync())
        {
            names.Add(r.GetString(0));
        }

        return names;
    }

    [Fact]
    public async Task Records_checksum_duration_user_and_version_and_is_idempotent()
    {
        using var w = await NewAsync();
        var sql = "CREATE TABLE t (id int);\r\nSELECT pg_sleep(0.3);";
        w.Add("sql/0001_slow.sql", sql);

        Assert.Equal(0, (await w.RunAsync("migrate")).Code);
        var again = await w.RunAsync("migrate");

        Assert.Equal(0, again.Code);
        Assert.Contains("up to date", again.Out, StringComparison.Ordinal);
        Assert.Equal(1, await w.HistoryCountAsync());
        Assert.Equal(Hash(sql), await w.ScalarAsync<string>("SELECT checksum FROM db_migrations"));
        Assert.True(await w.ScalarAsync<long>("SELECT execution_time_ms FROM db_migrations") >= 250, "duration must measure the SQL, not the insert");
        Assert.False(string.IsNullOrEmpty(await w.ScalarAsync<string>("SELECT executed_by FROM db_migrations")));
        Assert.Equal(Core.ToolVersion.Current, await w.ScalarAsync<string>("SELECT tool_version FROM db_migrations"));
        Assert.Equal("SUCCESS", await w.ScalarAsync<string>("SELECT status FROM db_migrations"));
    }

    [Fact]
    public async Task Existing_history_and_checksums_remain_valid()
    {
        using var w = await NewAsync();
        var first = "CREATE TABLE legacy (id int);\n";
        w.Add("sql/0001_legacy.sql", first);
        w.Add("sql/0002_next.sql", "CREATE TABLE next (id int);");

        // Exactly the DDL and row shape an earlier release produced.
        await w.ExecAsync("""
            CREATE TABLE "db_migrations" (
                id BIGSERIAL PRIMARY KEY, migration_number BIGINT NOT NULL, migration_name VARCHAR(255) NOT NULL,
                checksum VARCHAR(128) NOT NULL, applied_on TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                status VARCHAR(20) NOT NULL DEFAULT 'SUCCESS', execution_time_ms BIGINT, executed_by VARCHAR(255), tool_version VARCHAR(50),
                CONSTRAINT "uq_db_migrations_number" UNIQUE (migration_number), CONSTRAINT "uq_db_migrations_name" UNIQUE (migration_name));
            CREATE TABLE legacy (id int);
            """);
        await w.ExecAsync($"INSERT INTO db_migrations (migration_number, migration_name, checksum, execution_time_ms, executed_by, tool_version) VALUES (1, 'legacy', '{Hash(first)}', 5, 'old', '0.9.0')");

        var status = await w.RunAsync("status");
        Assert.Equal(0, status.Code);
        Assert.Contains("Applied", status.Out, StringComparison.Ordinal);

        Assert.Equal(0, (await w.RunAsync("migrate")).Code);
        Assert.Equal(2, await w.HistoryCountAsync());
        Assert.Equal("0.9.0", await w.ScalarAsync<string>("SELECT tool_version FROM db_migrations WHERE migration_number = 1"));
    }

    [Fact]
    public async Task Failing_migration_rolls_back_only_itself_stops_the_run_and_resumes_later()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        w.Add("sql/0002_b.sql", "CREATE TABLE b (id int);");
        var third = w.Add("sql/0003_c.sql", "CREATE TABLE c (id int);\nINSERT INTO does_not_exist VALUES (1);");
        w.Add("sql/0004_d.sql", "CREATE TABLE d (id int);");

        var failed = await w.RunAsync("migrate");

        Assert.Equal(4, failed.Code);
        Assert.Contains("0003_c.sql", failed.Err, StringComparison.Ordinal);
        Assert.Equal(2, await w.HistoryCountAsync());
        Assert.True(await w.TableExistsAsync("a") && await w.TableExistsAsync("b"));
        Assert.False(await w.TableExistsAsync("c"), "partial DDL of the failed migration must be rolled back");
        Assert.False(await w.TableExistsAsync("d"));

        File.WriteAllText(third, "CREATE TABLE c (id int);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);
        Assert.Equal(4, await w.HistoryCountAsync());
        Assert.True(await w.TableExistsAsync("d"));
    }

    [Fact]
    public async Task History_insert_failure_rolls_back_the_migration_sql()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);

        await w.ExecAsync("""
            CREATE FUNCTION deny_insert() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'history insert denied'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER deny BEFORE INSERT ON db_migrations FOR EACH ROW EXECUTE FUNCTION deny_insert();
            """);
        w.Add("sql/0002_b.sql", "CREATE TABLE b (id int);");

        var result = await w.RunAsync("migrate");

        Assert.Equal(4, result.Code);
        Assert.False(await w.TableExistsAsync("b"));
        Assert.Equal(1, await w.HistoryCountAsync());
    }

    [Fact]
    public async Task Modified_applied_migration_is_rejected_and_nothing_runs()
    {
        using var w = await NewAsync();
        var path = w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);

        File.WriteAllText(path, "CREATE TABLE a (id bigint);");
        w.Add("sql/0002_b.sql", "CREATE TABLE b (id int);");

        var result = await w.RunAsync("migrate");
        Assert.Equal(3, result.Code);
        Assert.Contains("Modified", result.Err, StringComparison.Ordinal);
        Assert.False(await w.TableExistsAsync("b"));
        Assert.Equal(3, (await w.RunAsync("status")).Code);
        Assert.Equal(3, (await w.RunAsync("validate")).Code);
    }

    [Fact]
    public async Task Missing_applied_migration_is_rejected()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        w.Add("sql/0002_b.sql", "CREATE TABLE b (id int);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);

        w.Delete("sql/0001_a.sql");
        w.Add("sql/0003_c.sql", "CREATE TABLE c (id int);");

        var result = await w.RunAsync("migrate");
        Assert.Equal(3, result.Code);
        Assert.Contains("Missing", result.Err, StringComparison.Ordinal);
        Assert.False(await w.TableExistsAsync("c"));
    }

    [Fact]
    public async Task Out_of_order_migration_is_rejected()
    {
        using var w = await NewAsync();
        w.Add("sql/0002_b.sql", "CREATE TABLE b (id int);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);

        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        var result = await w.RunAsync("migrate");

        Assert.Equal(3, result.Code);
        Assert.Contains("OutOfOrder", result.Err, StringComparison.Ordinal);
        Assert.False(await w.TableExistsAsync("a"));
    }

    [Fact]
    public async Task Concurrent_runners_apply_each_migration_exactly_once()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_slow.sql", "CREATE TABLE slow (id int); SELECT pg_sleep(1.5);");
        w.Add("sql/0002_next.sql", "CREATE TABLE next (id int);");

        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => w.RunAsync("migrate", "--lock-timeout", "30"))));

        Assert.All(runs, r => Assert.True(r.Code == 0, r.Err));
        Assert.Equal(2, await w.HistoryCountAsync());
        Assert.Equal(1, runs.Count(r => r.Out.Contains("Applied 2", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Lock_timeout_exits_5_and_leaves_the_database_untouched()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");

        await using var holder = new NpgsqlConnection(w.ConnectionString);
        await holder.OpenAsync();
        await using (var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@k)", holder))
        {
            cmd.Parameters.AddWithValue("k", PostgreSqlMigrationSession.LockKey);
            await cmd.ExecuteScalarAsync();
        }

        var result = await w.RunAsync("migrate", "--lock-timeout", "1");

        Assert.Equal(5, result.Code);
        Assert.False(await w.TableExistsAsync("db_migrations"));
        Assert.False(await w.TableExistsAsync("a"));
    }

    [Fact]
    public async Task Terminating_the_session_mid_migration_aborts_with_exit_6_and_commits_nothing()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        w.Add("sql/0002_long.sql", "CREATE TABLE long_running (id int); SELECT pg_sleep(60);");
        w.Add("sql/0003_c.sql", "CREATE TABLE c (id int);");

        var run = w.RunAsync("migrate");
        // Wait until the long statement is running, then kill the backend that holds the lock.
        for (var i = 0; i < 100 && await w.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE query LIKE '%pg_sleep(60)%' AND pid <> pg_backend_pid()") == 0; i++)
        {
            await Task.Delay(100);
        }

        await w.ExecAsync("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'dg-migrate' AND datname = current_database()");
        var result = await run;

        Assert.Equal(6, result.Code);
        Assert.Equal(1, await w.HistoryCountAsync());
        Assert.False(await w.TableExistsAsync("long_running"));
        Assert.False(await w.TableExistsAsync("c"));
        Assert.Equal(0, await w.AdvisoryLocksAfterSettlingAsync());
    }

    [Fact]
    public async Task Cancellation_exits_7_rolls_back_and_releases_the_lock()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_long.sql", "CREATE TABLE long_running (id int); SELECT pg_sleep(60);");
        using var cts = new CancellationTokenSource();

        var run = w.RunAsync(cts.Token, "migrate");
        await Task.Delay(1500);
        await cts.CancelAsync();
        var result = await run;

        Assert.Equal(7, result.Code);
        Assert.False(await w.TableExistsAsync("long_running"));
        Assert.Equal(0, await w.HistoryCountAsync());
        Assert.Equal(0, await w.AdvisoryLocksAfterSettlingAsync());
    }

    [Fact]
    public async Task Read_only_commands_never_modify_a_fresh_database()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");

        foreach (var args in new[] { new[] { "status" }, ["validate"], ["validate", "--files-only"], ["migrate", "--dry-run"] })
        {
            var r = await w.RunAsync(args);
            Assert.True(r.Code == 0, $"{string.Join(' ', args)}: {r.Err}");
        }

        Assert.False(await w.TableExistsAsync("db_migrations"));
        Assert.False(await w.TableExistsAsync("a"));
        Assert.Contains("1 pending", (await w.RunAsync("status")).Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_database_is_a_connection_failure_and_is_never_created()
    {
        var connection = new NpgsqlConnectionStringBuilder(pg.AdminConnectionString) { Database = "dgm_does_not_exist" }.ConnectionString;
        using var w = new Workspace(connection);
        w.Add("sql/0001_a.sql", "SELECT 1;");

        Assert.Equal(6, (await w.RunAsync("status")).Code);
        Assert.Equal(6, (await w.RunAsync("migrate")).Code);

        await using var admin = new NpgsqlConnection(pg.AdminConnectionString);
        await admin.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = 'dgm_does_not_exist'", admin);
        Assert.Equal(0L, await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Dollar_quoted_multi_statement_scripts_run()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_fn.sql", """
            CREATE TABLE t (id int);
            CREATE FUNCTION add_one(i int) RETURNS int AS $$ BEGIN RETURN i + 1; END; $$ LANGUAGE plpgsql;
            INSERT INTO t VALUES (add_one(1));
            """);
        var r = await w.RunAsync("migrate");
        Assert.True(r.Code == 0, r.Err);
        Assert.Equal(2, await w.ScalarAsync<int>("SELECT id FROM t"));
    }

    [Fact]
    public async Task Errors_never_leak_the_connection_string()
    {
        var connection = new NpgsqlConnectionStringBuilder(pg.AdminConnectionString) { Password = "super-secret-pw-123", Host = "127.0.0.1", Port = 1 }.ConnectionString;
        using var w = new Workspace(connection);
        w.Add("sql/0001_a.sql", "SELECT 1;");

        var r = await w.RunAsync("status");
        Assert.Equal(6, r.Code);
        Assert.DoesNotContain("super-secret-pw-123", r.Err + r.Out, StringComparison.Ordinal);
    }

    private static string Hash(string content)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.Replace("\r\n", "\n"))));

    [Fact]
    public async Task Baseline_adopts_an_existing_database_without_running_old_scripts_and_then_only_new_ones_run()
    {
        using var w = await NewAsync();
        // The database already contains the effects of the first two scripts (they were run by hand long ago).
        await w.ExecAsync("CREATE TABLE customers (id int PRIMARY KEY, email text); INSERT INTO customers VALUES (1, 'keep@me');");
        await w.ExecAsync("CREATE TABLE orders (id int PRIMARY KEY);");
        // Re-running these would fail ("already exists"), proving they are not executed.
        var first = "CREATE TABLE customers (id int PRIMARY KEY, email text);";
        w.Add("sql/0001_create_customers.sql", first);
        w.Add("sql/0002_create_orders.sql", "CREATE TABLE orders (id int PRIMARY KEY);");
        w.Add("sql/0003_add_orders_total.sql", "ALTER TABLE orders ADD COLUMN total numeric;");

        var dry = await w.RunAsync("baseline", "--through", "2", "--dry-run");
        Assert.Equal(0, dry.Code);
        Assert.False(await w.TableExistsAsync("db_migrations"), "dry run must not create the history table");

        var baseline = await w.RunAsync("baseline", "--through", "2");
        Assert.True(baseline.Code == 0, baseline.Err);
        Assert.Equal(2, await w.HistoryCountAsync());
        Assert.Equal(Hash(first), await w.ScalarAsync<string>("SELECT checksum FROM db_migrations WHERE migration_number = 1"));
        Assert.StartsWith("baseline", await w.ScalarAsync<string>("SELECT executed_by FROM db_migrations WHERE migration_number = 1") ?? "", StringComparison.Ordinal);
        Assert.Equal("keep@me", await w.ScalarAsync<string>("SELECT email FROM customers WHERE id = 1"));

        var status = await w.RunAsync("status");
        Assert.Equal(0, status.Code);
        Assert.Contains("1 pending", status.Out, StringComparison.Ordinal);

        var migrate = await w.RunAsync("migrate");
        Assert.True(migrate.Code == 0, migrate.Err);
        Assert.Equal(3, await w.HistoryCountAsync());
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM information_schema.columns WHERE table_name = 'orders' AND column_name = 'total'"));
        Assert.Equal("keep@me", await w.ScalarAsync<string>("SELECT email FROM customers WHERE id = 1"));

        // Baselined files are protected like any applied file.
        w.Add("sql/0001_create_customers.sql", first + " -- edited");
        Assert.Equal(3, (await w.RunAsync("status")).Code);
    }

    [Fact]
    public async Task Baseline_is_refused_once_history_exists_and_changes_nothing()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);

        var result = await w.RunAsync("baseline", "--through", "1");

        Assert.Equal(1, result.Code);
        Assert.Contains("Baseline refused", result.Err, StringComparison.Ordinal);
        Assert.Equal(1, await w.HistoryCountAsync());
    }
}
