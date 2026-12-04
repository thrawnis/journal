using Journal.Auth;
using Microsoft.Extensions.Configuration;

namespace Journal.Tests.Unit;

public class PasskeyRelyingPartyTests
{
    private static PasskeyRelyingParty Make(string origins, string? rpId = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Passkeys:Origins"] = origins, ["Passkeys:RpId"] = rpId,
        }).Build());

    [Theory]
    [InlineData("https://Journal.Example.com/", "https://journal.example.com")]
    [InlineData("https://journal.example.com:443", "https://journal.example.com")]
    [InlineData("https://journal.example.com:8443", "https://journal.example.com:8443")]
    [InlineData("journal.example.com", null)]
    [InlineData("ftp://journal.example.com", null)]
    public void NormalizesOrigins(string input, string? expected) => Assert.Equal(expected, PasskeyRelyingParty.Normalize(input));

    [Fact]
    public void EachAllowedAddressIsItsOwnSite()
    {
        var rp = Make("https://journal.example.com,https://diary.example.net");
        Assert.Equal(("https://journal.example.com", "journal.example.com"), rp.Resolve("https://journal.example.com", out _));
        Assert.Equal(("https://diary.example.net", "diary.example.net"), rp.Resolve("https://diary.example.net", out _));
    }

    [Fact]
    public void ARpIdIsUsedForAddressesUnderIt()
    {
        var rp = Make("https://journal.example.com,https://diary.other.net", rpId: "example.com");
        Assert.Equal("example.com", rp.Resolve("https://journal.example.com", out _)!.Value.rpId);
        Assert.Equal("diary.other.net", rp.Resolve("https://diary.other.net", out _)!.Value.rpId);
    }

    [Fact]
    public void LocalhostWorksWithoutHttps()
    {
        Assert.NotNull(Make("http://localhost:3014").Resolve("http://localhost:3014", out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("https://journal.example.com", "https://evil.example", "APP_ORIGINS")]
    [InlineData("http://journal.example.com", "http://journal.example.com", "HTTPS")]
    [InlineData("https://192.168.1.20", "https://192.168.1.20", "IP address")]
    [InlineData("https://journal.example.com", null, "couldn't tell")]
    public void ExplainsWhyPasskeysCantWork(string allowed, string? origin, string expected)
    {
        Assert.Null(Make(allowed).Resolve(origin, out var problem));
        Assert.Contains(expected, problem);
    }
}
