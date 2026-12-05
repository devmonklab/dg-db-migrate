using DG.DbMigrate.Core.Exceptions;
using DG.DbMigrate.Core.Validation;
using static DG.DbMigrate.UnitTests.TestData;

namespace DG.DbMigrate.UnitTests;

public class ValidatorTests
{
    [Fact]
    public void Sorts_numerically_not_lexicographically()
    {
        var files = MigrationValidator.Build([Script("10_b.sql"), Script("9_a.sql"), Script("0100_c.sql"), Script("20261203153000_d.sql")]);
        Assert.Equal([9L, 10L, 100L, 20261203153000L], files.Select(f => f.Version));
    }

    [Fact]
    public void Allows_gaps_and_merges_multiple_directories()
    {
        var files = MigrationValidator.Build([Script("0001_a.sql", dir: "/identity"), Script("0500_b.sql", dir: "/ticketing")]);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public void Rejects_duplicate_versions_even_with_different_leading_zeros()
    {
        var ex = Assert.Throws<MigrationValidationException>(() =>
            MigrationValidator.Build([Script("0001_a.sql", dir: "/one"), Script("1_b.sql", dir: "/two")]));
        Assert.Contains(ex.Errors, e => e.Contains("Duplicate migration version 1", StringComparison.Ordinal) && e.Contains("/one/0001_a.sql", StringComparison.Ordinal) && e.Contains("/two/1_b.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_duplicate_descriptions_because_history_requires_unique_names()
    {
        var ex = Assert.Throws<MigrationValidationException>(() => MigrationValidator.Build([Script("1_same.sql"), Script("2_same.sql")]));
        Assert.Contains(ex.Errors, e => e.Contains("Duplicate migration description 'same'", StringComparison.Ordinal));
    }

    [Fact]
    public void Reports_every_problem_with_file_paths()
    {
        var ex = Assert.Throws<MigrationValidationException>(() =>
            MigrationValidator.Build([Script("bad name.sql"), Script("2_empty.sql", sql: "  \n"), Script("3_ok.sql")]));
        Assert.Equal(2, ex.Errors.Count);
        Assert.Contains(ex.Errors, e => e.Contains("/m/bad name.sql", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("2_empty.sql", StringComparison.Ordinal) && e.Contains("empty", StringComparison.Ordinal));
    }

    [Fact]
    public void Snapshot_carries_the_exact_content_and_checksum()
    {
        var file = Assert.Single(MigrationValidator.Build([Script("1_a.sql", "SELECT 42;")]));
        Assert.Equal("SELECT 42;", file.Content);
        Assert.Equal(DG.DbMigrate.Core.Checksums.MigrationChecksum.Compute("SELECT 42;"), file.Checksum);
    }
}
