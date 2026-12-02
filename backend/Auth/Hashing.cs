using System.Security.Cryptography;
using System.Text;

namespace Journal.Auth;

public static class Hashing
{
    /// <summary>A random URL-safe token (for cookies and one-time links).</summary>
    public static string NewToken(int bytes = 48) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>SHA-256 (hex) — tokens are stored only as their hash.</summary>
    public static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
