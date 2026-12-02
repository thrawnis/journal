using System.Security.Cryptography;
using Journal.Auth;
using Microsoft.Extensions.Configuration;

namespace Journal.Tests.Unit;

public class EncryptionTests
{
    private static EncryptionService Service(byte[]? key = null) => new(key ?? RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void RoundTripsThroughAnAccountKey()
    {
        var enc = Service();
        var key = enc.Open(enc.NewWrappedKey());
        var c = key.Encrypt("Dear diary — ünïcødé ✨", Purpose.EntryContent);
        Assert.StartsWith("v1.", c);
        Assert.DoesNotContain("diary", c);
        Assert.Equal("Dear diary — ünïcødé ✨", key.Decrypt(c, Purpose.EntryContent));
    }

    [Fact]
    public void SameTextEncryptsDifferentlyEachTime()
    {
        var enc = Service();
        var key = enc.Open(enc.NewWrappedKey());
        Assert.NotEqual(key.Encrypt("same", Purpose.EntryContent), key.Encrypt("same", Purpose.EntryContent));
    }

    [Fact]
    public void ValuesAreBoundToTheirPurpose()
    {
        var enc = Service();
        var key = enc.Open(enc.NewWrappedKey());
        var c = key.Encrypt("secret", Purpose.EntryContent);
        Assert.ThrowsAny<CryptographicException>(() => key.Decrypt(c, Purpose.Summary));
    }

    [Fact]
    public void OneAccountsKeyCannotOpenAnothersData()
    {
        var enc = Service();
        var a = enc.Open(enc.NewWrappedKey());
        var b = enc.Open(enc.NewWrappedKey());
        Assert.ThrowsAny<CryptographicException>(() => b.Decrypt(a.Encrypt("mine", Purpose.EntryContent), Purpose.EntryContent));
    }

    [Fact]
    public void WrappedKeysNeedTheMasterKey()
    {
        var wrapped = Service().NewWrappedKey();
        Assert.ThrowsAny<CryptographicException>(() => Service().Open(wrapped));
    }

    [Fact]
    public void TamperedCiphertextIsRejected()
    {
        var enc = Service();
        var key = enc.Open(enc.NewWrappedKey());
        var c = key.Encrypt("hello world", Purpose.EntryContent);
        var bytes = Convert.FromBase64String(c[3..]);
        bytes[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => key.Decrypt("v1." + Convert.ToBase64String(bytes), Purpose.EntryContent));
    }

    [Fact]
    public void KeyedHashesAreStablePerAccountAndDifferBetweenAccounts()
    {
        var enc = Service();
        var a = enc.Open(enc.NewWrappedKey());
        var b = enc.Open(enc.NewWrappedKey());
        Assert.Equal(a.Hash("tag:work"), a.Hash("tag:work"));
        Assert.NotEqual(a.Hash("tag:work"), b.Hash("tag:work"));
        Assert.Equal(64, a.Hash("x").Length);
    }

    [Theory]
    [InlineData("change_me_to_a_random_key")]
    [InlineData("not base64 !!")]
    [InlineData("c2hvcnQ=")]   // "short": not 32 bytes
    public void RejectsUnusableMasterKeys(string raw)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["EncryptionKey"] = raw }).Build();
        Assert.Throws<InvalidOperationException>(() => new EncryptionService(cfg));
    }

    [Fact]
    public void RequiresAMasterKey()
    {
        var cfg = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() => new EncryptionService(cfg));
    }

    [Fact]
    public void RotationRewrapsAccountKeysWithoutChangingThem()
    {
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var newKey = RandomNumberGenerator.GetBytes(32);
        var before = Service(oldKey);
        var wrapped = before.NewWrappedKey();
        var cipher = before.Open(wrapped).Encrypt("kept", Purpose.EntryContent);

        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EncryptionKey"] = Convert.ToBase64String(newKey),
            ["EncryptionKeyPrevious"] = Convert.ToBase64String(oldKey),
        }).Build();
        var after = new EncryptionService(cfg);
        var rewrapped = after.RewrapFromPrevious(wrapped);
        Assert.NotNull(rewrapped);
        Assert.Equal("kept", after.Open(rewrapped!).Decrypt(cipher, Purpose.EntryContent));
        Assert.Null(after.RewrapFromPrevious(rewrapped!));   // already current
    }

    [Fact]
    public void ServerSecretsRoundTripAndAreBoundToTheirPurpose()
    {
        var enc = Service();
        var c = enc.ProtectServerSecret("JBSWY3DPEHPK3PXP", "totp:user1");
        Assert.Equal("JBSWY3DPEHPK3PXP", enc.UnprotectServerSecret(c, "totp:user1"));
        Assert.ThrowsAny<CryptographicException>(() => enc.UnprotectServerSecret(c, "totp:user2"));
    }

    [Fact]
    public void HashingHelpersAreSane()
    {
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", Hashing.Sha256("hello"));
        var t = Hashing.NewToken();
        Assert.DoesNotContain('+', t);
        Assert.DoesNotContain('/', t);
        Assert.NotEqual(t, Hashing.NewToken());
    }
}
