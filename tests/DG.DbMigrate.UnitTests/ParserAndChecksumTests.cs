using DG.DbMigrate.Core.Checksums;
using DG.DbMigrate.Core.Parsing;

namespace DG.DbMigrate.UnitTests;

public class ParserAndChecksumTests
{
    [Theory]
    [InlineData("0001_create_users", 1, "create_users")]
    [InlineData("1_a", 1, "a")]
    [InlineData("0123_some_long_name_2", 123, "some_long_name_2")]
    [InlineData("20261203153000_create_users", 20261203153000L, "create_users")]
    public void Parses_valid_names(string input, long version, string description)
    {
        Assert.True(MigrationNameParser.TryParse(input, out var v, out var d));
        Assert.Equal(version, v);
        Assert.Equal(description, d);
    }

    [Theory]
    [InlineData("create_users")]
    [InlineData("0001")]
    [InlineData("0001_Create_Users")]
    [InlineData("0001_")]
    [InlineData("_create_users")]
    [InlineData("0001_create-users")]
    [InlineData("0001__create")]
    [InlineData("-1_create_users")]
    [InlineData("9999999999999999999_too_long")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_invalid_names(string? input) => Assert.False(MigrationNameParser.TryParse(input, out _, out _));

    [Fact]
    public void Versions_are_numeric_so_leading_zeros_are_equivalent()
    {
        Assert.True(MigrationNameParser.TryParse("0007_a", out var a, out _));
        Assert.True(MigrationNameParser.TryParse("7_b", out var b, out _));
        Assert.Equal(a, b);
    }

    [Fact]
    public void Checksum_matches_the_sha256_test_vector() =>
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", MigrationChecksum.Compute("abc"));

    [Fact]
    public void Checksum_ignores_line_ending_style() =>
        Assert.Equal(MigrationChecksum.Compute("a\nb\nc\n"), MigrationChecksum.Compute("a\r\nb\r\nc\r\n"));

    [Fact]
    public void Checksum_is_compatible_with_2_0_0()
    {
        // Pinned independently (python hashlib): SHA-256 of the UTF-8 bytes with CRLF/CR normalised to LF, lowercase hex.
        const string expected = "12c83f983b0c94b9c7010dcc92149589d5fb01a3d32af8f6d699545d95db9040";
        Assert.Equal(expected, MigrationChecksum.Compute("CREATE TABLE t (id int);\n"));
        Assert.Equal(expected, MigrationChecksum.Compute("CREATE TABLE t (id int);\r\n"));
        Assert.NotEqual(MigrationChecksum.Compute("a"), MigrationChecksum.Compute("b"));
    }
}
