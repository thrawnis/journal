using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>The app lock: after time away, a sign-in asks for a passkey, code or password again, without signing out.</summary>
[Collection("app")]
public class AppLockTests(TestApp app)
{
    private async Task TurnOnAsync(TestApp.User u, int minutes = 5)
    {
        var r = await u.Client.PutAsJsonAsync("/api/auth/app-lock", new { minutes, reauthToken = await TestApp.ReauthAsync(u) });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    /// <summary>Pretends the person last used the app <paramref name="minutes"/> ago.</summary>
    private Task AwayAsync(TestApp.User u, int minutes) => app.WithDb(db => db.RefreshTokens.Where(r => r.UserId == u.UserId)
        .ExecuteUpdateAsync(s => s.SetProperty(r => r.ActiveAt, DateTime.UtcNow.AddMinutes(-minutes))));

    [Fact]
    public async Task OffByDefaultSoTimeAwayChangesNothing()
    {
        var u = await app.NewUserAsync();
        await AwayAsync(u, 600);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
        Assert.Equal(0, (await (await u.Client.GetAsync("/api/settings")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("appLockMinutes").GetInt32());
    }

    [Fact]
    public async Task TurningItOnNeedsAnIdentityCheckAndAnOfferedTime()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PutAsJsonAsync("/api/auth/app-lock", new { minutes = 5, reauthToken = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/auth/app-lock", new { minutes = 7, reauthToken = await TestApp.ReauthAsync(u) })).StatusCode);
        await TurnOnAsync(u, 15);
        Assert.Equal(15, (await (await u.Client.GetAsync("/api/settings")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("appLockMinutes").GetInt32());
        Assert.Equal(1, await app.WithDb(db => db.AuditEvents.CountAsync(a => a.UserId == u.UserId && a.Event == "APP_LOCK_ON")));
    }

    [Fact]
    public async Task UseKeepsItOpenAndTimeAwayLocksItWithoutSigningOut()
    {
        var u = await app.NewUserAsync();
        await TurnOnAsync(u);
        await AwayAsync(u, 4);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsync("/api/auth/active", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);

        await AwayAsync(u, 6);
        var locked = await u.Client.PostAsync("/api/auth/refresh", null);
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
        Assert.Equal("locked", (await locked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        // Being "active" with an access token left over doesn't open it again.
        await u.Client.PostAsync("/api/auth/active", null);
        Assert.Equal((HttpStatusCode)423, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
        // Still signed in: nothing was revoked, and it's still listed.
        Assert.True(await app.WithDb(db => db.RefreshTokens.AnyAsync(r => r.UserId == u.UserId && !r.IsRevoked)));

        var methods = await (await u.Client.PostAsync("/api/auth/unlock/methods", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(u.UserName, methods.GetProperty("userName").GetString());
        Assert.True(methods.GetProperty("totp").GetBoolean());
        Assert.False(methods.GetProperty("passkey").GetBoolean());
    }

    [Fact]
    public async Task UnlockingNeedsTheRightPasswordOrCode()
    {
        var u = await app.NewUserAsync();
        await TurnOnAsync(u);
        await AwayAsync(u, 30);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/auth/unlock", new { password = "wrong password!!" })).StatusCode);
        Assert.Equal((HttpStatusCode)423, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);

        var r = await u.Client.PostAsJsonAsync("/api/auth/unlock", new { totpCode = TestApp.TotpNow(u.TotpKey) });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(u.UserName, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userName").GetString());
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);

        await AwayAsync(u, 30);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsJsonAsync("/api/auth/unlock", new { password = u.Password })).StatusCode);
    }

    [Fact]
    public async Task SigningOutFromTheLockScreenEndsThatSignIn()
    {
        var u = await app.NewUserAsync();
        await TurnOnAsync(u);
        await AwayAsync(u, 10);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsync("/api/auth/unlock/sign-out", null)).StatusCode);
        Assert.False(await app.WithDb(db => db.RefreshTokens.AnyAsync(r => r.UserId == u.UserId && !r.IsRevoked)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/auth/unlock", new { password = u.Password })).StatusCode);
    }

    [Fact]
    public async Task WithoutASignInCookieThereIsNothingToUnlock()
    {
        var stranger = app.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsync("/api/auth/unlock/methods", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsJsonAsync("/api/auth/unlock", new { password = "x" })).StatusCode);
    }

    [Fact]
    public async Task LockingHidesPrivateJournalsAgain()
    {
        var u = await app.NewUserAsync();
        await TurnOnAsync(u);
        await app.WithDb(async db =>
        {
            var family = await db.RefreshTokens.Where(r => r.UserId == u.UserId && !r.IsRevoked).Select(r => r.FamilyId).FirstAsync();
            db.PrivateUnlocks.Add(new Journal.Models.PrivateUnlock { UserId = u.UserId, FamilyId = family, ExpiresAt = DateTime.UtcNow.AddMinutes(30) });
            return await db.SaveChangesAsync();
        });
        await AwayAsync(u, 10);
        Assert.Equal((HttpStatusCode)423, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
        Assert.False(await app.WithDb(db => db.PrivateUnlocks.AnyAsync(p => p.UserId == u.UserId)));
    }
}
