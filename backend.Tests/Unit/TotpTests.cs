using System.Text;
using Journal.Auth;

namespace Journal.Tests.Unit;

public class TotpTests
{
    // RFC 6238 test vectors (SHA-1 key "12345678901234567890"), last 6 digits.
    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void MatchesRfcVectors(long unixSeconds, string expected)
    {
        var key = Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal(expected, Totp.Code(key, unixSeconds / 30));
    }

    [Fact]
    public void VerifiesCurrentAndAdjacentCodesOnly()
    {
        const string key = "JBSWY3DPEHPK3PXP";
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var step = (long)(now - DateTime.UnixEpoch).TotalSeconds / 30;
        var bytes = Totp.FromBase32(key);
        Assert.True(Totp.Verify(key, Totp.Code(bytes, step), now));
        Assert.True(Totp.Verify(key, Totp.Code(bytes, step - 1), now));
        Assert.False(Totp.Verify(key, Totp.Code(bytes, step - 3), now));
        Assert.False(Totp.Verify(key, "12345", now));
        Assert.False(Totp.Verify(key, "abcdef", now));
        Assert.False(Totp.Verify(key, null, now));
    }

    [Fact]
    public void DecodesBase32()
    {
        Assert.Equal("Hello!", Encoding.ASCII.GetString(Totp.FromBase32("JBSWY3DPEE======")));
        Assert.Equal("Hello!", Encoding.ASCII.GetString(Totp.FromBase32("jbsw y3dp ee")));
    }
}
