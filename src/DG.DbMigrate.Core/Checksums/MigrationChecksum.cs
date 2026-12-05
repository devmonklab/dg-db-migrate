using System.Security.Cryptography;
using System.Text;

namespace DG.DbMigrate.Core.Checksums;

/// <summary>
/// The single checksum implementation: lowercase hex SHA-256 of the UTF-8 content after normalising
/// all line endings to LF. The algorithm is frozen: changing it would invalidate every recorded checksum.
/// </summary>
public static class MigrationChecksum
{
    public static string Compute(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var normalised = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalised)));
    }
}
