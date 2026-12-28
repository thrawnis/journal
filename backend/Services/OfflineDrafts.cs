using System.Security.Cryptography;
using System.Text;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>A draft as the device keeps it: sealed with the account's drafts public key (see <see cref="OfflineDrafts"/>).</summary>
public record SealedDraft(string? Id, string? Key, string? Period, int BaseVersion, string? WrappedKey, string? Iv, string? Data, string? KeyId);

/// <summary>What became of a draft: saved, unchanged, new (made as an entry of its own), added (to the entry its day already had), history (kept in the entry's
/// history, not saved over a newer version), later (its entry is in a private journal that isn't shown now: keep it), or unreadable.</summary>
public record DraftResult(string Id, string Status, string? Label = null);

/// <summary>
/// Offline writing. Each account has a drafts key pair: the public key goes to the person's devices, which seal what's
/// being written with it (a fresh AES-256-GCM key per draft, wrapped with RSA-OAEP-SHA256) and keep that in IndexedDB.
/// A device can write drafts but never read them back; only the server, with the private key (kept encrypted with the
/// account's own key), opens them, when they're sent, and saves them like any edit: never over a newer version.
/// </summary>
public class OfflineDrafts(AppDbContext db, EntryService entries, DayCombiner days)
{
    public const int MaxPerSync = 50, MaxDataChars = 3_000_000;

    /// <summary>The account's drafts public key (SubjectPublicKeyInfo, base64) and its id, made the first time.</summary>
    public async Task<(string PublicKey, string KeyId)> KeyAsync(string userId)
    {
        var u = await db.Users.FirstAsync(x => x.Id == userId);
        if (u.DraftPublicKey.Length == 0)
        {
            using var rsa = RSA.Create(3072);
            var key = await entries.KeyAsync(userId);
            u.DraftPublicKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
            u.DraftPrivateKeyEncrypted = key.EncryptBytes(rsa.ExportPkcs8PrivateKey(), Purpose.DraftKey);
            await db.SaveChangesAsync();
        }
        return (u.DraftPublicKey, KeyIdOf(u.DraftPublicKey));
    }

    public static string KeyIdOf(string publicKey) =>
        Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(publicKey)))[..16].ToLowerInvariant();

    /// <summary>What's bound to the draft's text, so a draft can't be moved to another entry or version.</summary>
    public static byte[] Bound(string keyId, string key, int baseVersion) => Encoding.UTF8.GetBytes($"{keyId}|{key}|{baseVersion}");

    /// <summary>The draft's text, or null when it can't be opened (another key, or changed).</summary>
    public static string? Open(byte[] privateKeyPkcs8, string keyId, SealedDraft d)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(privateKeyPkcs8, out _);
            var aesKey = rsa.Decrypt(Convert.FromBase64String(d.WrappedKey!), RSAEncryptionPadding.OaepSHA256);
            var iv = Convert.FromBase64String(d.Iv!);
            var sealedBytes = Convert.FromBase64String(d.Data!);
            if (aesKey.Length != 32 || iv.Length != 12 || sealedBytes.Length < 16) return null;
            var plain = new byte[sealedBytes.Length - 16];
            using var aes = new AesGcm(aesKey, 16);
            aes.Decrypt(iv, sealedBytes.AsSpan(0, plain.Length), sealedBytes.AsSpan(plain.Length), plain, Bound(keyId, d.Key!, d.BaseVersion));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return null; }
    }

    /// <summary>Saves each draft like an edit made from its base version. Never over a newer version, and nothing is dropped.</summary>
    public async Task<List<DraftResult>> SyncAsync(string userId, IReadOnlyList<SealedDraft> drafts)
    {
        var results = new List<DraftResult>();
        var u = await db.Users.AsNoTracking().FirstAsync(x => x.Id == userId);
        var key = await entries.KeyAsync(userId);
        byte[]? priv = u.DraftPrivateKeyEncrypted.Length > 0 ? key.DecryptBytes(u.DraftPrivateKeyEncrypted, Purpose.DraftKey) : null;
        var keyId = u.DraftPublicKey.Length > 0 ? KeyIdOf(u.DraftPublicKey) : "";
        foreach (var d in drafts.Take(MaxPerSync))
        {
            var id = d.Id ?? "";
            if (priv is null || d.KeyId != keyId || string.IsNullOrEmpty(d.Key) || (d.Data?.Length ?? 0) > MaxDataChars
                || Open(priv, keyId, d) is not { } text)
            {
                results.Add(new DraftResult(id, "unreadable"));
                continue;
            }
            try { results.Add(await SaveAsync(userId, key, d, text)); }
            catch (ArgumentException) { results.Add(new DraftResult(id, "unreadable")); }
            db.ChangeTracker.Clear();
        }
        return results;
    }

    private async Task<DraftResult> SaveAsync(string userId, UserKey key, SealedDraft d, string text)
    {
        var id = d.Id ?? "";
        Period.TryParse(d.Period, out var period);
        // Written offline as a new entry: "new:2026-06-01".
        if (d.Key!.StartsWith("new:", StringComparison.Ordinal))
        {
            if (!Period.TryParse(d.Key[4..], out var p)) return new DraftResult(id, "unreadable");
            if (EntryService.Normalize(text).Length == 0) return new DraftResult(id, "unchanged");
            return await NewAsync(userId, id, p, text);
        }
        if (!EntryRef.TryParse(d.Key, out var r)) return new DraftResult(id, "unreadable");
        var res = await entries.SaveAsync(userId, r, text, d.BaseVersion, reason: "offline");
        if (res.Status is SaveStatus.Saved or SaveStatus.Unchanged)
            return new DraftResult(id, res.Status == SaveStatus.Saved ? "saved" : "unchanged", res.Entry is { } e ? Period.Of(e).Label : null);

        if (res.Entry is { } current)
        {
            if (entries.Decrypt(key, current) == EntryService.Normalize(text)) return new DraftResult(id, "unchanged", Period.Of(current).Label);
            // A blank day written in elsewhere meanwhile: the draft is added to what's there.
            if (r.Date is not null && d.BaseVersion == 0)
                return await NewAsync(userId, id, Period.Of(current), text);
            await entries.KeepAsRevisionAsync(current, text, "offline");
            return new DraftResult(id, "history", Period.Of(current).Label);
        }

        // Its entry isn't to be found: in a private journal not shown now (keep the draft for later), or deleted (a new entry).
        if (r.Id is { } entryId && await db.Entries.IgnoreQueryFilters().AnyAsync(e => e.Id == entryId && e.UserId == userId && e.DeletedAt == null))
            return new DraftResult(id, "later");
        if (EntryService.Normalize(text).Length == 0) return new DraftResult(id, "unchanged");
        var where = period.Start != default ? period : new Period(DateOnly.FromDateTime(DateTime.UtcNow), DatePrecision.Day);
        return await NewAsync(userId, id, where, text);
    }

    /// <summary>A new entry, or for a day that has one, the writing added to it (once, if the draft is sent again).</summary>
    private async Task<DraftResult> NewAsync(string userId, string id, Period p, string text)
    {
        // (Added like new writing: what's under no hashtag goes in the default journal.)
        if (p.IsDay && await days.TakenByAsync(userId, p.Start, []) is { } there
            && await days.AddAsync(userId, there.Id, text, await entries.DefaultJournalAsync(userId) is { } j ? [j] : [], "offline") is not null)
            return new DraftResult(id, "added", p.Label);
        await entries.CreateAsync(userId, p, null, text, reason: "offline");
        return new DraftResult(id, "new", p.Label);
    }
}
