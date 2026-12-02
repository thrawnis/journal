using System.Security.Cryptography;
using System.Xml.Linq;
using Journal.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Unit;

public class DataProtectionKeyTests
{
    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static EncryptionService Service(string key, string? previous = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EncryptionKey"] = key, ["EncryptionKeyPrevious"] = previous,
        }).Build());

    private static MasterKeyXmlDecryptor Decryptor(EncryptionService enc) =>
        new(new ServiceCollection().AddSingleton(enc).BuildServiceProvider());

    private static readonly XElement Secret = new("key", new XElement("masterKey", "c2VjcmV0LWtleS1tYXRlcmlhbA=="));

    [Fact]
    public void KeysAreWrittenEncryptedAndReadBack()
    {
        var enc = Service(NewKey());
        var info = new MasterKeyXmlEncryptor(enc).Encrypt(Secret);

        Assert.DoesNotContain("c2VjcmV0", info.EncryptedElement.ToString());
        Assert.Equal(typeof(MasterKeyXmlDecryptor), info.DecryptorType);
        Assert.Equal(Secret.ToString(), Decryptor(enc).Decrypt(info.EncryptedElement).ToString());
    }

    [Fact]
    public void ADifferentMasterKeyCannotReadThem()
    {
        var info = new MasterKeyXmlEncryptor(Service(NewKey())).Encrypt(Secret);
        Assert.ThrowsAny<CryptographicException>(() => Decryptor(Service(NewKey())).Decrypt(info.EncryptedElement));
    }

    [Fact]
    public void KeysWrittenBeforeARotationStillOpen()
    {
        var oldKey = NewKey();
        var info = new MasterKeyXmlEncryptor(Service(oldKey)).Encrypt(Secret);
        var rotated = Service(NewKey(), previous: oldKey);
        Assert.Equal(Secret.ToString(), Decryptor(rotated).Decrypt(info.EncryptedElement).ToString());
    }
}
