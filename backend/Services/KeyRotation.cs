using Journal.Auth;
using Journal.Data;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Master-key rotation: start once with the new key in ENCRYPTION_KEY and the
/// old one in ENCRYPTION_KEY_PREVIOUS; every account key (and authenticator
/// secret) is re-wrapped with the new key. Journal content doesn't need
/// re-encrypting — it's under the account keys, which don't change.
/// </summary>
public static class KeyRotation
{
    public static async Task RunAsync(AppDbContext db, EncryptionService enc, ILogger log)
    {
        if (!enc.HasPreviousKey) return;
        var users = await db.Users.ToListAsync();
        var rewrapped = 0;
        foreach (var u in users)
        {
            var next = enc.RewrapFromPrevious(u.EncryptedDataKey);
            if (next is not null) { u.EncryptedDataKey = next; rewrapped++; }
        }
        var tokens = await db.UserTokens.ToListAsync();
        foreach (var t in tokens.Where(t => EncryptionService.IsSealed(t.Value)))
        {
            var purpose = $"{t.LoginProvider}:{t.Name}:{t.UserId}";
            try { enc.UnprotectServerSecret(t.Value!, purpose); }
            catch (System.Security.Cryptography.CryptographicException)
            {
                var old = enc.UnprotectWithPrevious(t.Value!, purpose);
                t.Value = enc.ProtectServerSecret(old, purpose);
            }
        }
        await db.SaveChangesAsync();
        log.LogWarning("Key rotation: {Count} account keys re-wrapped with the new ENCRYPTION_KEY. Remove ENCRYPTION_KEY_PREVIOUS from .env once you've confirmed sign-in works.", rewrapped);
    }
}
