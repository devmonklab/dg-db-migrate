using DG.DbMigrate.Core.Checksums;
using DG.DbMigrate.Core.Models;

namespace DG.DbMigrate.UnitTests;

internal static class TestData
{
    public static MigrationFile File(long version, string description = "x", string sql = "SELECT 1;")
        => new(version, description, $"{version:D4}_{description}.sql", $"/m/{version:D4}_{description}.sql", sql, MigrationChecksum.Compute(sql));

    public static AppliedMigration Applied(MigrationFile file, string status = "SUCCESS")
        => new(file.Version, file.Description, file.Checksum, DateTimeOffset.UnixEpoch, status);

    public static RawMigrationScript Script(string fileName, string sql = "SELECT 1;", string dir = "/m")
        => new($"{dir}/{fileName}", fileName, sql);

    public sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dgm-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public string Sub(string name)
        {
            var p = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(p);
            return p;
        }

        public string Write(string relative, string content)
        {
            var p = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, content);
            return p;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
