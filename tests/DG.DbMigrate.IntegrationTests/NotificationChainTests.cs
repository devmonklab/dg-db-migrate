namespace DG.DbMigrate.IntegrationTests;

/// <summary>
/// The real DG Notification Service chain (17 files): a dblink bootstrap that creates databases, partitioned tables,
/// a partition-maintenance function and data backfills. A copy lives in Fixtures/DgNotification.
/// </summary>
[Collection("postgres")]
public sealed class NotificationChainTests(PostgresFixture pg)
{
    private static readonly string[] Files = [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DgNotification"), "*.sql").Order()];

    private const string Seed = """
        INSERT INTO projects (id, name, created_by) VALUES ('11111111-1111-1111-1111-111111111111', 'keep-project', gen_random_uuid());
        INSERT INTO sms_gateways (id, provider_name, adapter_type, gateway_config, supports_masking, supports_non_masking, sender_ids, masking_sms_price_per_unit, created_by)
            VALUES ('22222222-2222-2222-2222-222222222222', 'keep-gw', 'x', '{}', true, false, '{s}', 1, gen_random_uuid());
        INSERT INTO project_environments (id, name, project_id, environment_id, client_id, client_secret, created_by)
            SELECT '33333333-3333-3333-3333-333333333333', 'keep-pe', '11111111-1111-1111-1111-111111111111', id, 'cid', 'sec', gen_random_uuid() FROM environments WHERE env_code = 'DEV';
        INSERT INTO project_environment_gateways (project_environment_id, sms_gateway_id, priority, created_by)
            VALUES ('33333333-3333-3333-3333-333333333333', '22222222-2222-2222-2222-222222222222', 1, gen_random_uuid());
        INSERT INTO sms_requests (project_environment_id, recipient, is_masking_sms)
            VALUES ('33333333-3333-3333-3333-333333333333', '+8801', false);
        """;

    /// <summary>The first 14 files applied with data, the last 3 pending, and the 1219 column created by hand.</summary>
    private async Task<Workspace> StagedAsync(string manualSql)
    {
        var w = new Workspace(await pg.CreateDatabaseAsync());
        foreach (var f in Files[..14])
        {
            w.Add("sql/" + Path.GetFileName(f), File.ReadAllText(f));
        }

        var first = await w.RunAsync("migrate");
        Assert.True(first.Code == 0, first.Out + first.Err);
        await w.ExecAsync(Seed);
        foreach (var f in Files[14..])
        {
            w.Add("sql/" + Path.GetFileName(f), File.ReadAllText(f));
        }

        await w.ExecAsync(manualSql);
        return w;
    }

    [Theory]
    [InlineData("ALTER TABLE public.project_environments ADD COLUMN archived_at TIMESTAMPTZ")]
    [InlineData("ALTER TABLE public.project_environments ADD COLUMN archived_at TIMESTAMPTZ, ADD CONSTRAINT ck_pe_archived_disabled CHECK (archived_at IS NULL OR NOT is_enabled)")]
    public async Task Manual_column_in_the_real_chain_is_reconciled_and_history_aligns(string manual)
    {
        Assert.Equal(17, Files.Length);
        using var w = await StagedAsync(manual);

        var r = await w.RunAsync("migrate");
        var output = r.Out + r.Err;

        Assert.True(r.Code == 0, output);
        Assert.Contains("Total migration files:         17", output, StringComparison.Ordinal);
        Assert.Contains("Applied migrations:            17", output, StringComparison.Ordinal);
        Assert.Contains("Pending migrations:            0", output, StringComparison.Ordinal);
        Assert.Contains("Failed migrations:             0", output, StringComparison.Ordinal);
        Assert.Contains("Reconciled migrations:         1", output, StringComparison.Ordinal);
        Assert.DoesNotContain("not adopted", output, StringComparison.Ordinal);
        Assert.Contains("Result: Success" + Environment.NewLine, output, StringComparison.Ordinal);
        Assert.DoesNotContain("not checked", output, StringComparison.Ordinal);
        Assert.Equal(17, await w.HistoryCountAsync());
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_pe_archived_disabled'"));
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM project_environments WHERE name = 'keep-pe'"));
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM sms_requests"));
        Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM project_environment_gateways"));
        Assert.Equal(0, (await w.RunAsync("validate")).Code);
        Assert.Equal(0, (await w.RunAsync("migrate")).Code);
        Assert.Equal(17, await w.HistoryCountAsync());
    }

    [Fact]
    public async Task Reference_replay_skips_only_the_server_wide_statements()
    {
        var role = "dgm_role_" + Guid.NewGuid().ToString("N");
        using var w = new Workspace(await pg.CreateDatabaseAsync());
        w.Add("sql/0001_boot.sql", $"CREATE ROLE {role};\nCREATE TABLE t (id int PRIMARY KEY);\nCREATE INDEX ix_t ON t (id);");
        try
        {
            Assert.Equal(0, (await w.RunAsync("migrate")).Code);
            await w.ExecAsync("INSERT INTO t VALUES (1)");
            w.Add("sql/0002_more.sql", "ALTER TABLE t ADD COLUMN extra text, ADD CONSTRAINT ck_t CHECK (id > 0);");
            await w.ExecAsync("ALTER TABLE t ADD COLUMN extra text");

            var r = await w.RunAsync("migrate");
            var output = r.Out + r.Err;

            Assert.True(r.Code == 0, output);
            Assert.Contains("Reconciled migrations:         1", output, StringComparison.Ordinal);
            Assert.Contains("Result: Success" + Environment.NewLine, output, StringComparison.Ordinal);
            Assert.DoesNotContain("not checked", output, StringComparison.Ordinal);
            Assert.Equal(1L, await w.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_t'"));
        }
        finally
        {
            await w.ExecAsync($"DROP ROLE IF EXISTS {role}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_chain_without_createdb_still_adopts_the_manual_column_on_its_own_evidence(bool constraintAlsoExists)
    {
        using var staged = await StagedAsync("ALTER TABLE public.project_environments ADD COLUMN archived_at TIMESTAMPTZ"
            + (constraintAlsoExists ? ", ADD CONSTRAINT ck_pe_archived_disabled CHECK (archived_at IS NULL OR NOT is_enabled)" : ""));
        var role = "dgm_owner_" + Guid.NewGuid().ToString("N");
        await staged.ExecAsync($"""
            CREATE ROLE {role} LOGIN PASSWORD 'pw' NOCREATEDB;
            GRANT CREATE, USAGE ON SCHEMA public TO {role};
            DO $$ DECLARE t text; BEGIN
                FOR t IN SELECT tablename FROM pg_tables WHERE schemaname = 'public' LOOP
                    EXECUTE format('ALTER TABLE public.%I OWNER TO {role}', t);
                END LOOP;
            END $$;
            """);
        try
        {
            using var w = new Workspace(new Npgsql.NpgsqlConnectionStringBuilder(staged.ConnectionString) { Username = role, Password = "pw" }.ConnectionString);
            foreach (var f in Files)
            {
                w.Add("sql/" + Path.GetFileName(f), File.ReadAllText(f));
            }

            var r = await w.RunAsync("migrate");
            var output = r.Out + r.Err;

            Assert.True(r.Code == 0, output);
            Assert.Contains("Applied migrations:            17", output, StringComparison.Ordinal);
            Assert.Contains("Reconciled migrations:         1", output, StringComparison.Ordinal);
            Assert.Contains("Success with warnings", output, StringComparison.Ordinal);
            Assert.Contains("Schema drifts detected:        not checked", output, StringComparison.Ordinal);
            Assert.Equal(17, await staged.HistoryCountAsync());
            Assert.Equal(1L, await staged.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_pe_archived_disabled'"));
            Assert.Equal(1L, await staged.ScalarAsync<long>("SELECT count(*) FROM project_environments WHERE name = 'keep-pe'"));
        }
        finally
        {
            await staged.ExecAsync($"DROP OWNED BY {role}; DROP ROLE IF EXISTS {role}");
        }
    }
}
