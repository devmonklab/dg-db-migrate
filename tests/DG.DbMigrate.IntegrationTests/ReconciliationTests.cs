using Npgsql;

namespace DG.DbMigrate.IntegrationTests;

/// <summary>Manually applied migrations and schema drift.</summary>
[Collection("postgres")]
public sealed class ReconciliationTests(PostgresFixture pg)
{
    private const string Users = """
        CREATE TABLE users (id int PRIMARY KEY, email varchar(100) NOT NULL, note text DEFAULT 'n/a');
        CREATE INDEX ix_users_email ON users (email);
        """;

    private const string Orders = """
        CREATE TABLE orders (id serial PRIMARY KEY, user_id int NOT NULL, total numeric(10,2),
            CONSTRAINT fk_orders_user FOREIGN KEY (user_id) REFERENCES users (id));
        """;

    private const string Seed = "INSERT INTO users (id, email) VALUES (1, 'keep@me');\nINSERT INTO orders (user_id, total) VALUES (1, 9.50);";

    private async Task<Workspace> NewAsync() => new(await pg.CreateDatabaseAsync());

    /// <summary>Two applied migrations plus business data.</summary>
    private async Task<Workspace> MigratedAsync()
    {
        var w = await NewAsync();
        w.Add("sql/0001_users.sql", Users);
        w.Add("sql/0002_orders.sql", Orders);
        var first = await w.RunAsync("migrate");
        Assert.True(first.Code == 0, first.Out + first.Err);
        await w.ExecAsync(Seed);
        return w;
    }

    private static async Task<string> MigrateAsync(Workspace w, int expectedCode = 0)
    {
        var r = await w.RunAsync("migrate");
        Assert.True(r.Code == expectedCode, $"exit {r.Code}\n{r.Out}\n{r.Err}");
        return r.Out + r.Err;
    }

    private static async Task DataIntactAsync(Workspace w)
    {
        Assert.Equal("keep@me", await w.ScalarAsync<string>("SELECT email FROM users WHERE id = 1"));
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM orders WHERE total = 9.50"));
    }

    private static Task<bool> ColumnExistsAsync(Workspace w, string table, string column)
        => w.ScalarAsync<bool>($"SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = '{table}' AND column_name = '{column}')");

    [Fact]
    public async Task Clean_database_reports_success_and_leaves_no_reference_database()
    {
        using var w = await MigratedAsync();
        var out1 = await MigrateAsync(w);

        Assert.Contains("Result: Success" + Environment.NewLine, out1, StringComparison.Ordinal);
        Assert.Contains("Schema drifts detected:        0", out1, StringComparison.Ordinal);
        Assert.Equal(0L, await w.ScalarAsync<long>("SELECT count(*) FROM pg_database WHERE datname LIKE 'dg_migrate_ref_%'"));
    }

    [Fact]
    public async Task Fully_manual_migration_is_adopted_and_later_ones_run()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_users.sql", Users);
        w.Add("sql/0002_orders.sql", Orders);
        w.Add("sql/0003_more.sql", "CREATE TABLE more (id int);");
        await w.ExecAsync(Users);
        await w.ExecAsync(Orders);
        await w.ExecAsync(Seed);

        var output = await MigrateAsync(w);

        Assert.Contains("Reconciled migrations:         2", output, StringComparison.Ordinal);
        Assert.Contains("Newly executed migrations:     1", output, StringComparison.Ordinal);
        Assert.Equal(3, await w.HistoryCountAsync());
        Assert.StartsWith("reconciled", await w.ScalarAsync<string>("SELECT executed_by FROM db_migrations WHERE migration_number = 1") ?? "", StringComparison.Ordinal);
        await DataIntactAsync(w);
        Assert.Equal(0, (await w.RunAsync("validate")).Code);
        await MigrateAsync(w);
        Assert.Equal(3, await w.HistoryCountAsync());
    }

    [Fact]
    public async Task Partially_manual_migration_is_completed()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_users.sql", Users);
        await w.ExecAsync("CREATE TABLE users (id int PRIMARY KEY, email varchar(100) NOT NULL); INSERT INTO users VALUES (1, 'keep@me');");

        await MigrateAsync(w);

        Assert.True(await ColumnExistsAsync(w, "users", "note"));
        Assert.True(await w.TableExistsAsync("ix_users_email"));
        Assert.Equal(1, await w.HistoryCountAsync());
        Assert.Equal("keep@me", await w.ScalarAsync<string>("SELECT email FROM users"));
    }

    [Fact]
    public async Task Compatible_manual_column_does_not_fail_its_migration()
    {
        using var w = await MigratedAsync();
        w.Add("sql/0003_phone.sql", "ALTER TABLE users ADD COLUMN phone text;");
        await w.ExecAsync("ALTER TABLE users ADD COLUMN phone text");

        await MigrateAsync(w);

        Assert.Equal(3, await w.HistoryCountAsync());
        await DataIntactAsync(w);
    }

    [Fact]
    public async Task Incompatible_manual_column_fails_and_records_nothing()
    {
        using var w = await MigratedAsync();
        w.Add("sql/0003_phone.sql", "ALTER TABLE users ADD COLUMN phone int;");
        await w.ExecAsync("ALTER TABLE users ADD COLUMN phone text; UPDATE users SET phone = 'abc'");

        var output = await MigrateAsync(w, 4);

        Assert.Contains("phone", output, StringComparison.Ordinal);
        Assert.Contains("Result: Failed", output, StringComparison.Ordinal);
        Assert.Equal(2, await w.HistoryCountAsync());
        Assert.Equal("abc", await w.ScalarAsync<string>("SELECT phone FROM users"));
    }

    [Fact]
    public async Task Manually_applied_migration_containing_data_changes_is_never_adopted()
    {
        using var w = await NewAsync();
        const string sql = "CREATE TABLE t (id int); INSERT INTO t VALUES (1);";
        w.Add("sql/0001_t.sql", sql);
        await w.ExecAsync(sql);

        var output = await MigrateAsync(w, 4);

        Assert.Contains("data", output, StringComparison.Ordinal);
        Assert.Equal(0, await w.HistoryCountAsync());
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM t"));
    }

    [Fact]
    public async Task Extra_objects_are_preserved_and_reported_as_warnings()
    {
        using var w = await MigratedAsync();
        await w.ExecAsync("""
            ALTER TABLE users ADD COLUMN extra text;
            UPDATE users SET extra = 'mine';
            CREATE TABLE side (id int);
            CREATE INDEX ix_extra ON users (note);
            ALTER TABLE orders ADD CONSTRAINT ck_total CHECK (total > 0);
            """);

        var output = await MigrateAsync(w);

        Assert.Contains("Result: Success with warnings", output, StringComparison.Ordinal);
        Assert.Contains("Unresolved schema drifts:      4", output, StringComparison.Ordinal);
        Assert.Contains("ck_total", output, StringComparison.Ordinal);
        Assert.Equal("mine", await w.ScalarAsync<string>("SELECT extra FROM users"));
        Assert.True(await w.TableExistsAsync("side"));
    }

    [Fact]
    public async Task Dropped_column_index_and_foreign_key_are_restored_without_history_changes()
    {
        using var w = await MigratedAsync();
        await w.ExecAsync("ALTER TABLE users DROP COLUMN note; DROP INDEX ix_users_email; ALTER TABLE orders DROP CONSTRAINT fk_orders_user;");

        var output = await MigrateAsync(w);

        Assert.Contains("Schema drifts resolved:        3", output, StringComparison.Ordinal);
        Assert.Contains("not recovered", output, StringComparison.Ordinal);
        Assert.True(await ColumnExistsAsync(w, "users", "note"));
        Assert.True(await w.TableExistsAsync("ix_users_email"));
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE conname = 'fk_orders_user'"));
        Assert.Equal(2, await w.HistoryCountAsync());
        await DataIntactAsync(w);
        Assert.Contains("Schema drifts detected:        0", await MigrateAsync(w), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dropped_primary_key_is_restored_but_duplicates_block_it()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_k.sql", "CREATE TABLE k (id int PRIMARY KEY);");
        await MigrateAsync(w);
        await w.ExecAsync("INSERT INTO k VALUES (1); ALTER TABLE k DROP CONSTRAINT k_pkey;");
        await MigrateAsync(w);
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE conname = 'k_pkey'"));

        await w.ExecAsync("ALTER TABLE k DROP CONSTRAINT k_pkey; INSERT INTO k VALUES (1);");
        var output = await MigrateAsync(w, 3);

        Assert.Contains("k_pkey", output, StringComparison.Ordinal);
        Assert.Equal(2L, await w.ScalarAsync<long>("SELECT count(*) FROM k"));
    }

    [Fact]
    public async Task Missing_table_is_recreated_empty_with_a_data_loss_warning()
    {
        using var w = await MigratedAsync();
        await w.ExecAsync("DROP TABLE orders");

        var output = await MigrateAsync(w);

        Assert.Contains("Success with warnings", output, StringComparison.Ordinal);
        Assert.Contains("not recovered", output, StringComparison.Ordinal);
        await w.ExecAsync("INSERT INTO orders (user_id) VALUES (1)");
        Assert.Contains("Schema drifts detected:        0", await MigrateAsync(w), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ALTER TABLE users ALTER COLUMN email TYPE varchar(50)", 0, "character varying(100)")]
    [InlineData("ALTER TABLE users ALTER COLUMN email TYPE text", 0, "text")]
    [InlineData("ALTER TABLE users ALTER COLUMN email TYPE bytea USING email::bytea", 3, "bytea")]
    public async Task Changed_datatype_is_converted_only_when_widening(string change, int code, string typeAfter)
    {
        using var w = await MigratedAsync();
        await w.ExecAsync(change);

        await MigrateAsync(w, code);

        Assert.Equal(typeAfter, await w.ScalarAsync<string>("SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'users'::regclass AND attname = 'email'"));
    }

    [Fact]
    public async Task Default_and_nullability_are_restored_only_when_existing_rows_allow()
    {
        using var w = await MigratedAsync();
        await w.ExecAsync("ALTER TABLE users ALTER COLUMN note SET DEFAULT 'other'; ALTER TABLE users ALTER COLUMN email DROP NOT NULL;");
        await MigrateAsync(w);
        await w.ExecAsync("INSERT INTO users (id, email) VALUES (2, 'b')");
        Assert.Equal("n/a", await w.ScalarAsync<string>("SELECT note FROM users WHERE id = 2"));

        await w.ExecAsync("ALTER TABLE users ALTER COLUMN email DROP NOT NULL; INSERT INTO users (id) VALUES (3);");
        var output = await MigrateAsync(w, 3);
        Assert.Contains("email", output, StringComparison.Ordinal);
        Assert.Contains("Result: Failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Renamed_column_is_not_replaced_by_an_empty_one()
    {
        using var w = await MigratedAsync();
        await w.ExecAsync("ALTER TABLE users RENAME COLUMN email TO mail");

        var output = await MigrateAsync(w, 3);

        Assert.Contains("renamed", output, StringComparison.Ordinal);
        Assert.False(await ColumnExistsAsync(w, "users", "email"));
    }

    [Fact]
    public async Task Intentional_later_changes_are_not_reported_and_pending_manual_drop_is_not_restored()
    {
        using var w = await MigratedAsync();
        w.Add("sql/0003_drop_note.sql", "ALTER TABLE users DROP COLUMN note;");
        await w.ExecAsync("ALTER TABLE users DROP COLUMN note");

        var output = await MigrateAsync(w);

        Assert.Contains("Schema drifts detected:        0", output, StringComparison.Ordinal);
        Assert.False(await ColumnExistsAsync(w, "users", "note"));
        Assert.Equal(3, await w.HistoryCountAsync());
    }

    [Fact]
    public async Task Drift_is_repaired_before_a_pending_migration_that_depends_on_it()
    {
        using var w = await MigratedAsync();
        w.Add("sql/0003_ix.sql", "CREATE INDEX ix_note ON users (note);");
        await w.ExecAsync("ALTER TABLE users DROP COLUMN note");

        await MigrateAsync(w);

        Assert.Equal(3, await w.HistoryCountAsync());
    }

    /// <summary>Guards existing users: a rich, untouched schema must never be reported as drifted.</summary>
    [Fact]
    public async Task Varied_untouched_schema_reports_no_drift()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_all.sql", """
            CREATE SCHEMA app;
            CREATE EXTENSION IF NOT EXISTS pgcrypto;
            CREATE TYPE app.state AS ENUM ('new', 'done');
            CREATE TABLE app.job (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, ref uuid NOT NULL DEFAULT gen_random_uuid() UNIQUE,
                state app.state NOT NULL DEFAULT 'new', tags text[] DEFAULT '{}', n int CHECK (n > 0),
                double_n int GENERATED ALWAYS AS (n * 2) STORED, at timestamptz NOT NULL DEFAULT now());
            CREATE INDEX ix_job_open ON app.job ((n + 1), at DESC) WHERE state = 'new';
            CREATE SEQUENCE ticket_seq INCREMENT 5;
            CREATE TABLE log (id serial, at date NOT NULL) PARTITION BY RANGE (at);
            CREATE TABLE log_2026 PARTITION OF log FOR VALUES FROM ('2026-01-01') TO ('2027-01-01');
            CREATE INDEX ix_log_at ON log (at);
            CREATE VIEW open_jobs AS SELECT id, state FROM app.job WHERE state = 'new';
            CREATE MATERIALIZED VIEW job_count AS SELECT count(*) AS n FROM app.job;
            CREATE FUNCTION touch() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              NEW.at := now(); -- ; not a statement end
              RETURN NEW;
            END $$;
            CREATE TRIGGER job_touch BEFORE UPDATE ON app.job FOR EACH ROW EXECUTE FUNCTION touch();
            INSERT INTO app.job (n) VALUES (1);
            """);
        await MigrateAsync(w);

        var output = await MigrateAsync(w);

        Assert.Contains("Schema drifts detected:        0", output, StringComparison.Ordinal);
        Assert.Contains("Result: Success" + Environment.NewLine, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fully_manual_script_with_every_kind_of_object_is_adopted()
    {
        using var w = await NewAsync();
        const string sql = """
            CREATE SCHEMA app;
            CREATE TYPE app.state AS ENUM ('new', 'done');
            CREATE SEQUENCE ticket_seq;
            CREATE TABLE app.job (id serial PRIMARY KEY, state app.state NOT NULL DEFAULT 'new', n int);
            ALTER TABLE app.job ADD CONSTRAINT ck_n CHECK (n > 0);
            CREATE UNIQUE INDEX ix_job_n ON app.job (n);
            CREATE VIEW open_jobs AS SELECT id FROM app.job WHERE state = 'new';
            CREATE FUNCTION touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER job_touch BEFORE UPDATE ON app.job FOR EACH ROW EXECUTE FUNCTION touch();
            COMMENT ON TABLE app.job IS 'jobs; all of them';
            """;
        w.Add("sql/0001_all.sql", sql);
        await w.ExecAsync(sql);

        var output = await MigrateAsync(w);

        Assert.Contains("Reconciled migrations:         1", output, StringComparison.Ordinal);
        Assert.Contains("Result: Success" + Environment.NewLine, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_path_configured_on_the_database_is_honoured()
    {
        using var w = await NewAsync();
        var db = new NpgsqlConnectionStringBuilder(w.ConnectionString).Database;
        await w.ExecAsync($"ALTER DATABASE {db} SET search_path = app, public");
        w.Add("sql/0001_a.sql", "CREATE SCHEMA app; CREATE TABLE a (id int);");
        await MigrateAsync(w);

        Assert.Contains("Schema drifts detected:        0", await MigrateAsync(w), StringComparison.Ordinal);
        Assert.False(await w.TableExistsAsync("public.a"));
    }

    [Fact]
    public async Task Reconciliation_never_drops_stored_data()
    {
        using var w = await NewAsync();
        w.Add("sql/0001_t.sql", "CREATE TABLE t (id int, a text);");
        await MigrateAsync(w);
        const string sql = "ALTER TABLE t ADD COLUMN b int;\nALTER TABLE t DROP COLUMN a;\nALTER TABLE t ADD COLUMN a text;";
        w.Add("sql/0002_recreate.sql", sql);
        await w.ExecAsync(sql + " INSERT INTO t VALUES (1, 2, 'precious');");

        var output = await MigrateAsync(w, 4);

        Assert.Contains("drop existing columns", output, StringComparison.Ordinal);
        Assert.Equal("precious", await w.ScalarAsync<string>("SELECT a FROM t"));
        Assert.Equal(1, await w.HistoryCountAsync());
    }

    [Fact]
    public async Task Renamed_table_is_reported_once_and_not_recreated()
    {
        using var w = await MigratedAsync();
        await w.ExecAsync("ALTER TABLE orders RENAME TO orders_old");

        var output = await MigrateAsync(w, 3);

        Assert.Contains("renamed", output, StringComparison.Ordinal);
        Assert.False(await w.TableExistsAsync("orders"));
    }

    [Fact]
    public async Task Without_createdb_permission_migrate_still_works_and_warns()
    {
        using var w = await NewAsync();
        var role = "r" + Guid.NewGuid().ToString("N");
        await w.ExecAsync($"CREATE ROLE {role} LOGIN PASSWORD 'pw'; GRANT CREATE, USAGE ON SCHEMA public TO {role};");
        w.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");
        using var limited = new Workspace(new NpgsqlConnectionStringBuilder(w.ConnectionString) { Username = role, Password = "pw" }.ConnectionString);
        limited.Add("sql/0001_a.sql", "CREATE TABLE a (id int);");

        var output = await MigrateAsync(limited);

        Assert.Contains("Schema drift check skipped", output, StringComparison.Ordinal);
        Assert.Contains("Success with warnings", output, StringComparison.Ordinal);
        Assert.Equal(1, await w.HistoryCountAsync());
    }

    // Fails only in the throw-away reference database, so the full schema check is unavailable while everything else runs.
    private const string NoReference = "DO $$ BEGIN IF current_database() LIKE 'dg_migrate_ref_%' THEN RAISE EXCEPTION 'no reference'; END IF; END $$;\n";

    private async Task<Workspace> WithoutReferenceAsync()
    {
        var w = await NewAsync();
        w.Add("sql/0001_a.sql", NoReference + "CREATE TABLE a (id int PRIMARY KEY, name text);");
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);
        await w.ExecAsync("INSERT INTO a VALUES (1, 'keep')");
        return w;
    }

    [Fact]
    public async Task Without_a_reference_a_compatible_column_is_adopted_and_its_missing_constraint_added()
    {
        using var w = await WithoutReferenceAsync();
        w.Add("sql/0002_b.sql", "ALTER TABLE a ADD COLUMN age int NOT NULL DEFAULT 0, ADD CONSTRAINT ck_a_age CHECK (age >= 0);");
        await w.ExecAsync("ALTER TABLE a ADD COLUMN age int NOT NULL DEFAULT 0");

        var output = await MigrateAsync(w);

        Assert.Contains("Reconciled migrations:         1", output, StringComparison.Ordinal);
        Assert.Contains("Success with warnings", output, StringComparison.Ordinal);
        Assert.Contains("Schema drifts detected:        not checked", output, StringComparison.Ordinal);
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_a_age'"));
        Assert.Equal(2, await w.HistoryCountAsync());
        Assert.Equal("keep", await w.ScalarAsync<string>("SELECT name FROM a"));
    }

    [Theory]
    [InlineData("ALTER TABLE a ADD COLUMN age bigint", "ALTER TABLE a ADD COLUMN age int;", "age")]
    [InlineData("ALTER TABLE a ADD COLUMN age int NOT NULL DEFAULT 0", "ALTER TABLE a ADD COLUMN age int;", "age")]
    [InlineData("ALTER TABLE a ADD COLUMN age int, ADD CONSTRAINT ck_a CHECK (age > 0)", "ALTER TABLE a ADD COLUMN age int, ADD CONSTRAINT ck_a CHECK (age >= 0);", "ck_a")]
    [InlineData("CREATE INDEX ix_a_name ON a (id)", "CREATE INDEX ix_a_name ON a (name);", "ix_a_name")]
    [InlineData("CREATE TABLE b (id int)", "CREATE TABLE b (id int, extra int);", "CREATE TABLE b")]
    public async Task Without_a_reference_a_different_or_unverifiable_object_is_refused_and_nothing_recorded(string manual, string script, string expected)
    {
        using var w = await WithoutReferenceAsync();
        w.Add("sql/0002_b.sql", script);
        await w.ExecAsync(manual);

        var output = await MigrateAsync(w, 4);

        Assert.Contains("cannot be verified on their own", output, StringComparison.Ordinal);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Equal(1, await w.HistoryCountAsync());
        Assert.Equal("keep", await w.ScalarAsync<string>("SELECT name FROM a"));
    }

    [Fact]
    public async Task Without_a_reference_a_compatible_existing_index_is_adopted()
    {
        using var w = await WithoutReferenceAsync();
        w.Add("sql/0002_b.sql", "CREATE UNIQUE INDEX ux_a_name ON a (lower(name)) WHERE name IS NOT NULL;");
        await w.ExecAsync("CREATE UNIQUE INDEX ux_a_name ON a (lower(name)) WHERE name IS NOT NULL");

        var output = await MigrateAsync(w);

        Assert.Contains("Reconciled migrations:         1", output, StringComparison.Ordinal);
        Assert.Equal(2, await w.HistoryCountAsync());
    }
}
