using DG.DbMigrate.Core.Abstractions;
using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Execution;
using DG.DbMigrate.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using static DG.DbMigrate.UnitTests.TestData;

namespace DG.DbMigrate.UnitTests;

public class RunnerTests
{
    private sealed class Source(params RawMigrationScript[] scripts) : IMigrationSource
    {
        public Task<IReadOnlyList<RawMigrationScript>> LoadAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RawMigrationScript>>(scripts);
    }

    private sealed class FakeDb(params AppliedMigration[] history) : IMigrationDatabase
    {
        public List<string> Calls { get; } = [];
        public string? FailOn { get; set; }
        public Task<IMigrationSession> OpenSessionAsync(CancellationToken ct) { Calls.Add("open"); return Task.FromResult<IMigrationSession>(new Session(this)); }

        private sealed class Session(FakeDb db) : IMigrationSession
        {
            public Task<IReadOnlyList<AppliedMigration>> GetHistoryAsync(CancellationToken ct) { db.Calls.Add("history"); return Task.FromResult<IReadOnlyList<AppliedMigration>>(db.History); }
            public Task AcquireLockAsync(TimeSpan t, CancellationToken ct) { db.Calls.Add("lock"); return Task.CompletedTask; }
            public Task EnsureHistoryAsync(CancellationToken ct) { db.Calls.Add("ensure"); return Task.CompletedTask; }
            public Task<bool> ApplyAsync(MigrationFile m, IReadOnlyList<MigrationFile> all, CancellationToken ct)
            {
                db.Calls.Add("apply:" + m.Version);
                return m.Description == db.FailOn ? throw new MigrationExecutionException(m, new InvalidOperationException("boom")) : Task.FromResult(false);
            }
            public Task<SchemaCheck> CheckSchemaAsync(IReadOnlyList<MigrationFile> all, int applied, CancellationToken ct) => Task.FromResult(SchemaCheck.Empty);
            public Task BaselineAsync(IReadOnlyList<MigrationFile> m, CancellationToken ct) { db.Calls.Add("baseline:" + string.Join(",", m.Select(x => x.Version))); return Task.CompletedTask; }
            public ValueTask DisposeAsync() { db.Calls.Add("dispose"); return ValueTask.CompletedTask; }
        }

        public AppliedMigration[] History { get; } = history;
    }

    private static MigrationRunner Runner(IMigrationSource s, IMigrationDatabase d) => new(s, d, TimeSpan.FromSeconds(1), NullLogger<MigrationRunner>.Instance);

    [Fact]
    public async Task Migrate_locks_then_ensures_history_then_reads_history_then_applies_in_order()
    {
        var db = new FakeDb();
        var result = await Runner(new Source(Script("0002_b.sql"), Script("0001_a.sql")), db).MigrateAsync(false, default);
        Assert.Equal(["open", "lock", "ensure", "history", "apply:1", "apply:2", "dispose"], db.Calls);
        Assert.Equal(2, result.Applied.Count);
    }

    [Fact]
    public async Task Dry_run_never_locks_ensures_or_applies()
    {
        var db = new FakeDb();
        var result = await Runner(new Source(Script("0001_a.sql")), db).MigrateAsync(true, default);
        Assert.Equal(["open", "history", "dispose"], db.Calls);
        Assert.True(result.DryRun);
        Assert.Single(result.Plan.Pending);
    }

    [Fact]
    public async Task Blocked_plan_aborts_before_applying_anything()
    {
        var db = new FakeDb(Applied(File(5, "e")));
        await Assert.ThrowsAsync<MigrationIntegrityException>(() => Runner(new Source(Script("0001_a.sql")), db).MigrateAsync(false, default));
        Assert.DoesNotContain(db.Calls, c => c.StartsWith("apply", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failure_stops_later_migrations()
    {
        var db = new FakeDb { FailOn = "b" };
        var result = await Runner(new Source(Script("0001_a.sql"), Script("0002_b.sql"), Script("0003_c.sql")), db).MigrateAsync(false, default);
        Assert.Equal(2, result.Failure?.Migration.Version);
        Assert.Single(result.Applied);
        Assert.Equal(["apply:1", "apply:2"], db.Calls.Where(c => c.StartsWith("apply", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Invalid_files_never_open_a_database_session()
    {
        var db = new FakeDb();
        await Assert.ThrowsAsync<MigrationValidationException>(() => Runner(new Source(Script("nope.sql")), db).MigrateAsync(false, default));
        Assert.Empty(db.Calls);
    }

    [Fact]
    public async Task Cancellation_before_apply_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner(new Source(Script("0001_a.sql")), new FakeDb()).MigrateAsync(false, cts.Token));
    }

    [Fact]
    public async Task Baseline_records_only_versions_up_to_the_limit_without_applying_and_never_runs_sql()
    {
        var db = new FakeDb();
        var result = await Runner(new Source(Script("0001_a.sql"), Script("0002_b.sql"), Script("0003_c.sql")), db).BaselineAsync(2, false, default);
        Assert.Equal(["open", "lock", "ensure", "history", "baseline:1,2", "dispose"], db.Calls);
        Assert.Equal([1L, 2L], result.Recorded.Select(f => f.Version));
    }

    [Fact]
    public async Task Baseline_dry_run_does_not_lock_or_write()
    {
        var db = new FakeDb();
        var result = await Runner(new Source(Script("0001_a.sql")), db).BaselineAsync(1, true, default);
        Assert.Equal(["open", "history", "dispose"], db.Calls);
        Assert.True(result.DryRun);
    }

    [Fact]
    public async Task Baseline_is_refused_when_history_already_exists()
    {
        var db = new FakeDb(Applied(File(1, "a")));
        var ex = await Assert.ThrowsAsync<InvalidConfigurationException>(() => Runner(new Source(Script("0001_a.sql")), db).BaselineAsync(1, false, default));
        Assert.Contains("Baseline refused", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(db.Calls, c => c.StartsWith("baseline", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Baseline_with_no_file_at_or_below_the_limit_is_rejected()
        => await Assert.ThrowsAsync<InvalidConfigurationException>(() => Runner(new Source(Script("0005_a.sql")), new FakeDb()).BaselineAsync(2, false, default));
}
