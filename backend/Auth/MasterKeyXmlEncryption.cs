using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace Journal.Auth;

/// <summary>
/// Encrypts ASP.NET's data-protection keys (which protect sign-in step cookies)
/// with the server master key before they're written to disk, so the keys
/// folder holds nothing usable on its own.
/// </summary>
public sealed class MasterKeyXmlEncryptor(EncryptionService encryption) : IXmlEncryptor
{
    internal const string Purpose = "dataprotection-key";

    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        var sealedValue = encryption.ProtectServerSecret(plaintextElement.ToString(SaveOptions.DisableFormatting), Purpose);
        var element = new XElement("encryptedKey",
            new XComment(" Encrypted with the server master key (ENCRYPTION_KEY). "),
            new XElement("value", sealedValue));
        return new EncryptedXmlInfo(element, typeof(MasterKeyXmlDecryptor));
    }
}

/// <summary>Created by the data-protection system (it passes the service provider).</summary>
public sealed class MasterKeyXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        var encryption = services.GetRequiredService<EncryptionService>();
        var value = (string?)encryptedElement.Element("value") ?? throw new CryptographicException("Missing encrypted key value.");
        string xml;
        try { xml = encryption.UnprotectServerSecret(value, MasterKeyXmlEncryptor.Purpose); }
        catch (CryptographicException) when (encryption.HasPreviousKey)
        {
            // During a master-key rotation, keys written under the old master key.
            xml = encryption.UnprotectWithPrevious(value, MasterKeyXmlEncryptor.Purpose);
        }
        return XElement.Parse(xml);
    }
}
