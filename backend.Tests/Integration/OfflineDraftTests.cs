using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Journal.Services;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

[Collection("app")]
public class OfflineDraftTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<JsonElement>(); }

    /// <summary>Seals a draft the way the browser does (AES-256-GCM, the key wrapped with RSA-OAEP-SHA256).</summary>
    internal static object Seal(string publicKey, string keyId, string id, string key, int baseVersion, string text, string? period = null)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        var aesKey = RandomNumberGenerator.GetBytes(32);
        var iv = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(text);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(aesKey, 16)) aes.Encrypt(iv, plain, cipher, tag, OfflineDrafts.Bound(keyId, key, baseVersion));
        return new
        {
            id, key, period, baseVersion, keyId,
            wrappedKey = Convert.ToBase64String(rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256)),
            iv = Convert.ToBase64String(iv), data = Convert.ToBase64String([.. cipher, .. tag]),
        };
    }

    private static async Task<(string pub, string keyId)> KeyAsync(TestApp.User u)
    {
        var k = await Json(await u.Client.GetAsync("/api/drafts/key"));
        return (k.GetProperty("publicKey").GetString()!, k.GetProperty("keyId").GetString()!);
    }

    private static async Task<List<JsonElement>> SyncAsync(TestApp.User u, params object[] drafts) =>
        (await Json(await u.Client.PostAsJsonAsync("/api/drafts/sync", new { drafts }))).GetProperty("results").EnumerateArray().ToList();

    [Fact]
    public async Task TheKeyIsMadeOnceAndItsPrivateHalfIsEncrypted()
    {
        var u = await app.NewUserAsync();
        var (pub, keyId) = await KeyAsync(u);
        Assert.Equal((pub, keyId), await KeyAsync(u));
        var priv = await app.WithDb(db => db.Users.Where(x => x.Id == u.UserId).Select(x => x.DraftPrivateKeyEncrypted).FirstAsync());
        Assert.NotEmpty(priv);
        Assert.False(priv.StartsWith("MII"));   // not a bare PKCS#8 key
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().GetAsync("/api/drafts/key")).StatusCode);
    }

    [Fact]
    public async Task SavesDraftsLikeEditsAndNeverOverANewerVersion()
    {
        var u = await app.NewUserAsync();
        var (pub, keyId) = await KeyAsync(u);
        var first = await Json(await u.Client.PutAsJsonAsync("/api/entries/2026-03-01", new { content = "Morning", baseVersion = 0 }));
        var id = first.GetProperty("entry").GetProperty("id").GetString()!;

        // An edit from the current version: saved.
        var r = await SyncAsync(u, Seal(pub, keyId, "d1", id, 1, "Morning, then rain", "2026-03-01"));
        Assert.Equal("saved", r[0].GetProperty("status").GetString());
        var day = await Json(await u.Client.GetAsync($"/api/entries/{id}"));
        Assert.Equal("Morning, then rain", day.GetProperty("content").GetString()!.Trim());
        Assert.Equal(2, day.GetProperty("version").GetInt32());

        // From an older version: kept in the entry's history, the entry left as it is.
        r = await SyncAsync(u, Seal(pub, keyId, "d2", id, 1, "Morning, offline edit", "2026-03-01"));
        Assert.Equal("history", r[0].GetProperty("status").GetString());
        Assert.Equal("Morning, then rain", (await Json(await u.Client.GetAsync($"/api/entries/{id}"))).GetProperty("content").GetString()!.Trim());
        var history = await Json(await u.Client.GetAsync($"/api/entries/{id}/revisions"));
        Assert.Contains(history.EnumerateArray(), x => x.GetProperty("reason").GetString() == "offline");

        // A new entry written offline, and a blank day someone wrote in meanwhile, which it's added to (once).
        r = await SyncAsync(u,
            Seal(pub, keyId, "d3", "new:2026-03-02", 0, "Written on the train"),
            Seal(pub, keyId, "d4", "2026-03-01", 0, "Evening thoughts", "2026-03-01"));
        r = [.. r, .. await SyncAsync(u, Seal(pub, keyId, "d4", "2026-03-01", 0, "Evening thoughts", "2026-03-01"))];
        Assert.Equal(["new", "added", "added"], r.Select(x => x.GetProperty("status").GetString()));
        Assert.Single((await Json(await u.Client.GetAsync("/api/entries/day/2026-03-02"))).EnumerateArray());
        Assert.Equal("Morning, then rain\n\nEvening thoughts\n", Assert.Single((await Json(await u.Client.GetAsync("/api/entries/day/2026-03-01"))).EnumerateArray()).GetProperty("content").GetString());

        // A deleted entry's draft comes back as a new entry, so nothing is lost.
        await u.Client.DeleteAsync($"/api/entries/{id}");
        r = await SyncAsync(u, Seal(pub, keyId, "d5", id, 2, "After deleting", "2026-03-01"));
        Assert.Equal("new", r[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task RefusesDraftsItCantOpen()
    {
        var u = await app.NewUserAsync();
        var (pub, keyId) = await KeyAsync(u);
        var other = await app.NewUserAsync();
        var (otherPub, otherKeyId) = await KeyAsync(other);

        var moved = (Dictionary<string, object?>)ToDict(Seal(pub, keyId, "a", "new:2026-01-01", 0, "Hello"));
        moved["key"] = "new:2026-01-02";   // moved to another entry: no longer opens
        var r = await SyncAsync(u, Seal(otherPub, otherKeyId, "b", "new:2026-01-01", 0, "Not yours"), moved);
        Assert.All(r, x => Assert.Equal("unreadable", x.GetProperty("status").GetString()));
        Assert.Empty((await Json(await u.Client.GetAsync("/api/entries/day/2026-01-01"))).EnumerateArray());
        Assert.Empty((await Json(await u.Client.GetAsync("/api/entries/day/2026-01-02"))).EnumerateArray());
    }

    private static Dictionary<string, object?> ToDict(object o) =>
        o.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(o));
}
