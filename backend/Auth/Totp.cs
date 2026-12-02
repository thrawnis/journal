using System.Security.Cryptography;

namespace Journal.Auth;

/// <summary>RFC 6238 time-based codes (30 s, 6 digits, ±1 step), for checking a new authenticator before it replaces the old one.</summary>
public static class Totp
{
    public static bool Verify(string base32Key, string? code, DateTime? now = null)
    {
        var c = (code ?? "").Replace(" ", "");
        if (c.Length != 6 || !c.All(char.IsDigit)) return false;
        var key = FromBase32(base32Key);
        var step = (long)((now ?? DateTime.UtcNow) - DateTime.UnixEpoch).TotalSeconds / 30;
        for (var offset = -1; offset <= 1; offset++)
            if (CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(Code(key, step + offset)), System.Text.Encoding.ASCII.GetBytes(c)))
                return true;
        return false;
    }

    public static string Code(byte[] key, long step)
    {
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var o = hash[^1] & 0x0f;
        var bin = ((hash[o] & 0x7f) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    public static byte[] FromBase32(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        s = s.TrimEnd('=').Replace(" ", "").ToUpperInvariant();
        var output = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var ch in s)
        {
            var v = alphabet.IndexOf(ch);
            if (v < 0) throw new FormatException("Invalid base32.");
            buffer = (buffer << 5) | v; bits += 5;
            if (bits >= 8) { output.Add((byte)(buffer >> (bits - 8))); bits -= 8; }
        }
        return output.ToArray();
    }
}
