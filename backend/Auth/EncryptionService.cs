using System.Security.Cryptography;
using System.Text;

namespace Journal.Auth;

/// <summary>
/// Envelope encryption (AES-256-GCM).
///
/// The server master key (ENCRYPTION_KEY, never stored in the database) wraps
/// one random data key per account. Everything an account writes — entries,
/// earlier versions, AI summaries and embeddings, tag names — is encrypted with
/// that account's key, so a copy of the database (or a backup) reveals nothing
/// without the master key, and one account's key opens nothing of another's.
///
/// Ciphertext format: "v1." + base64(nonce[12] | tag[16] | ciphertext). Each
/// value is bound to its purpose (associated data), so an encrypted value
/// can't be moved into a different kind of field.
/// </summary>
public sealed class EncryptionService
{
    private const int NonceSize = 12, TagSize = 16, KeySize = 32;
    private const string Prefix = "v1.";
    private readonly byte[] _masterKey;
    private readonly byte[]? _previousMasterKey;

    public EncryptionService(IConfiguration config)
    {
        _masterKey = ParseKey(config["EncryptionKey"], "EncryptionKey (ENCRYPTION_KEY)")
            ?? throw new InvalidOperationException("EncryptionKey (ENCRYPTION_KEY) must be set. Generate one with: openssl rand -base64 32");
        _previousMasterKey = ParseKey(config["EncryptionKeyPrevious"], "EncryptionKeyPrevious (ENCRYPTION_KEY_PREVIOUS)");
    }

    /// <summary>For tests.</summary>
    public EncryptionService(byte[] masterKey)
    {
        if (masterKey.Length != KeySize) throw new ArgumentException("Master key must be 32 bytes.");
        _masterKey = masterKey;
    }

    public static byte[]? ParseKey(string? raw, string name)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Contains("change_me", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{name} is still the placeholder. Generate one with: openssl rand -base64 32");
        byte[] key;
        try { key = Convert.FromBase64String(raw.Trim()); }
        catch (FormatException) { throw new InvalidOperationException($"{name} must be base64 (openssl rand -base64 32)."); }
        if (key.Length != KeySize)
            throw new InvalidOperationException($"{name} must decode to exactly 32 bytes (openssl rand -base64 32); it decodes to {key.Length}.");
        return key;
    }

    public bool HasPreviousKey => _previousMasterKey is not null;

    /// <summary>A new random account key, wrapped with the master key, ready to store.</summary>
    public string NewWrappedKey() => Seal(RandomNumberGenerator.GetBytes(KeySize), _masterKey, "dek");

    /// <summary>Opens an account's key for use in this request.</summary>
    public UserKey Open(string wrappedKey) => new(Unseal(wrappedKey, _masterKey, "dek"));

    /// <summary>
    /// Key rotation: re-wraps an account key that is still wrapped with the
    /// previous master key. Returns null when it's already on the current key.
    /// </summary>
    public string? RewrapFromPrevious(string wrappedKey)
    {
        try { Unseal(wrappedKey, _masterKey, "dek"); return null; }
        catch (CryptographicException) when (_previousMasterKey is not null)
        {
            var dek = Unseal(wrappedKey, _previousMasterKey, "dek");
            return Seal(dek, _masterKey, "dek");
        }
    }

    /// <summary>Server-level secrets that aren't one account's content (e.g. authenticator keys).</summary>
    public string ProtectServerSecret(string plaintext, string purpose) =>
        Seal(Encoding.UTF8.GetBytes(plaintext), _masterKey, "srv:" + purpose);

    public string UnprotectServerSecret(string ciphertext, string purpose) =>
        Encoding.UTF8.GetString(Unseal(ciphertext, _masterKey, "srv:" + purpose));

    public string UnprotectWithPrevious(string ciphertext, string purpose) =>
        Encoding.UTF8.GetString(Unseal(ciphertext, _previousMasterKey ?? throw new InvalidOperationException("No previous key."), "srv:" + purpose));

    /// <summary>A keyed signature (HMAC-SHA256, URL-safe) for links the server hands out, e.g. unsubscribe links.</summary>
    public string ServerMac(string purpose, string value)
    {
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, _masterKey, 32, info: Encoding.UTF8.GetBytes("journal-server-mac-v1:" + purpose));
        var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool IsSealed(string? value) => value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    internal static string Seal(byte[] plaintext, byte[] key, string purpose)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var cipher = new byte[plaintext.Length];
        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, plaintext, cipher, tag, Encoding.UTF8.GetBytes(purpose));
        var combined = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(combined, 0);
        tag.CopyTo(combined, NonceSize);
        cipher.CopyTo(combined, NonceSize + TagSize);
        return Prefix + Convert.ToBase64String(combined);
    }

    internal static byte[] Unseal(string value, byte[] key, string purpose)
    {
        if (!IsSealed(value)) throw new CryptographicException("Not an encrypted value.");
        var combined = Convert.FromBase64String(value[Prefix.Length..]);
        if (combined.Length < NonceSize + TagSize) throw new CryptographicException("Encrypted value is truncated.");
        var plain = new byte[combined.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(combined.AsSpan(0, NonceSize), combined.AsSpan(NonceSize + TagSize), combined.AsSpan(NonceSize, TagSize),
            plain, Encoding.UTF8.GetBytes(purpose));
        return plain;
    }
}

/// <summary>One account's opened data key. Encrypts and decrypts that account's values.</summary>
public sealed class UserKey
{
    private readonly byte[] _key;
    private readonly byte[] _indexKey;

    internal UserKey(byte[] key)
    {
        _key = key;
        // A separate key for keyed hashes, so a hash never reuses the encryption key.
        _indexKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: Encoding.UTF8.GetBytes("journal-index-v1"));
    }

    public string Encrypt(string plaintext, string purpose) =>
        EncryptionService.Seal(Encoding.UTF8.GetBytes(plaintext), _key, purpose);

    public string Decrypt(string ciphertext, string purpose) =>
        Encoding.UTF8.GetString(EncryptionService.Unseal(ciphertext, _key, purpose));

    public string? DecryptOrNull(string? ciphertext, string purpose) =>
        string.IsNullOrEmpty(ciphertext) ? null : Decrypt(ciphertext, purpose);

    public string EncryptBytes(byte[] data, string purpose) => EncryptionService.Seal(data, _key, purpose);
    public byte[] DecryptBytes(string ciphertext, string purpose) => EncryptionService.Unseal(ciphertext, _key, purpose);

    /// <summary>Keyed hash (hex): equal inputs give equal hashes for this account only.</summary>
    public string Hash(string value) =>
        Convert.ToHexString(HMACSHA256.HashData(_indexKey, Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}

/// <summary>The "purpose" labels values are bound to.</summary>
public static class Purpose
{
    public const string EntryContent = "entry.content";
    public const string EntryTitle = "entry.title";
    public const string EntryMood = "entry.mood";
    public const string Photo = "entry.photo";
    public const string PhotoThumb = "entry.photo-thumb";
    public const string VoiceNote = "entry.voice-note";
    public const string DraftKey = "user.drafts-private-key";
    public const string RevisionContent = "entry.revision";
    public const string Summary = "entry.summary";
    public const string Embedding = "entry.embedding";
    public const string RejectedTags = "entry.rejected-tags";
    public const string BlurSuggestion = "entry.blur-suggestion";
    public const string BlurRejected = "entry.blur-rejected";
    public const string TagName = "tag.name";
    public const string SavedSearches = "user.saved-searches";
    public const string ReminderEmail = "user.reminder-email";
    public const string SsoName = "user.sso-name";
    public const string TemplateName = "template.name";
    public const string TemplateContent = "template.content";
}
