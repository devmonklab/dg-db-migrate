using DG.DbMigrate.Core.Models;
using DG.DbMigrate.Core.Planning;
using static DG.DbMigrate.UnitTests.TestData;

namespace DG.DbMigrate.UnitTests;

public class PlannerTests
{
    private static MigrationState StateOf(MigrationPlan plan, long version) => plan.Entries.Single(e => e.Version == version).State;

    [Fact]
    public void Fresh_database_everything_pending_in_order()
    {
        var plan = MigrationPlanner.Create([File(2, "b"), File(1, "a")], []);
        Assert.Equal([1L, 2L], plan.Pending.Select(p => p.Version));
        Assert.False(plan.IsBlocked);
    }

    [Fact]
    public void Applied_and_pending()
    {
        var f1 = File(1, "a");
        var plan = MigrationPlanner.Create([f1, File(2, "b")], [Applied(f1)]);
        Assert.Equal(MigrationState.Applied, StateOf(plan, 1));
        Assert.Equal(MigrationState.Pending, StateOf(plan, 2));
        Assert.Single(plan.Pending);
    }

    [Fact]
    public void Modified_when_checksum_differs_and_blocks()
    {
        var original = File(1, "a", "SELECT 1;");
        var edited = File(1, "a", "SELECT 2;");
        var plan = MigrationPlanner.Create([edited], [Applied(original)]);
        Assert.Equal(MigrationState.Modified, StateOf(plan, 1));
        Assert.True(plan.IsBlocked);
    }

    [Fact]
    public void Line_ending_only_change_is_not_a_modification()
    {
        var plan = MigrationPlanner.Create([File(1, "a", "A\r\nB\r\n")], [Applied(File(1, "a", "A\nB\n"))]);
        Assert.Equal(MigrationState.Applied, StateOf(plan, 1));
    }

    [Fact]
    public void Missing_when_applied_without_file_and_blocks()
    {
        var plan = MigrationPlanner.Create([], [Applied(File(1, "a"))]);
        Assert.Equal(MigrationState.Missing, StateOf(plan, 1));
        Assert.True(plan.IsBlocked);
    }

    [Fact]
    public void Out_of_order_when_unapplied_is_older_than_highest_applied_and_blocks()
    {
        var plan = MigrationPlanner.Create([File(1, "a"), File(2, "b"), File(3, "c")], [Applied(File(2, "b"))]);
        Assert.Equal(MigrationState.OutOfOrder, StateOf(plan, 1));
        Assert.Equal(MigrationState.Pending, StateOf(plan, 3));
        Assert.True(plan.IsBlocked);
    }

    [Fact]
    public void Gaps_are_not_out_of_order()
    {
        var plan = MigrationPlanner.Create([File(1, "a"), File(5, "b"), File(900, "c")], [Applied(File(1, "a"))]);
        Assert.False(plan.IsBlocked);
        Assert.Equal(2, plan.Pending.Count);
    }

    [Fact]
    public void Non_successful_history_row_is_invalid_and_blocks()
    {
        var f = File(1, "a");
        var plan = MigrationPlanner.Create([f], [Applied(f, status: "FAILED")]);
        Assert.Equal(MigrationState.Invalid, StateOf(plan, 1));
        Assert.True(plan.IsBlocked);
    }

    [Fact]
    public void Planning_is_deterministic()
    {
        var files = new[] { File(3, "c"), File(1, "a"), File(2, "b") };
        var history = new[] { Applied(File(1, "a")) };
        Assert.Equal(
            MigrationPlanner.Create(files, history).Entries.Select(e => (e.Version, e.State)),
            MigrationPlanner.Create(files.Reverse().ToArray(), history).Entries.Select(e => (e.Version, e.State)));
    }
}
