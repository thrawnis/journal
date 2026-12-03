using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

[Collection("app")]
public class AuthTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task SignInNeedsPasswordAndSecondFactor()
    {
        var u = await app.NewUserAsync();
        var c = app.NewClient();
        var login = await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = false });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var body = await Json(login);
        Assert.True(body.GetProperty("requiresMfa").GetBoolean());
        Assert.False(body.TryGetProperty("accessToken", out _));
        Assert.True(body.GetProperty("methods").GetProperty("totp").GetBoolean());
        Assert.False(body.GetProperty("methods").GetProperty("passkey").GetBoolean());

        var wrong = await c.PostAsJsonAsync("/api/auth/mfa/totp/verify", new { userId = u.UserId, code = "000000" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var ok = await c.PostAsJsonAsync("/api/auth/mfa/totp/verify", new { userId = u.UserId, code = TestApp.TotpNow(u.TotpKey) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.False(string.IsNullOrEmpty((await Json(ok)).GetProperty("accessToken").GetString()));
    }

    [Fact]
    public async Task AnAuthenticatorCodeWorksOnlyOnce()
    {
        var u = await app.NewUserAsync();
        var code = TestApp.TotpNow(u.TotpKey);
        async Task<HttpStatusCode> SignIn()
        {
            var c = app.NewClient();
            await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = false });
            return (await c.PostAsJsonAsync("/api/auth/mfa/totp/verify", new { userId = u.UserId, code })).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await SignIn());
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn());   // someone who saw it can't reuse it
    }

    [Fact]
    public async Task WrongPasswordAndUnknownUserLookTheSame()
    {
        var u = await app.NewUserAsync();
        var c = app.NewClient();
        var a = await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = "nope nope nope", rememberMe = false });
        var b = await c.PostAsJsonAsync("/api/auth/login", new { userName = "nobody_here_" + Guid.NewGuid().ToString("N")[..6], password = "nope nope nope", rememberMe = false });
        Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, b.StatusCode);
        Assert.Equal((await Json(a)).GetProperty("message").GetString(), (await Json(b)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task SecondFactorStepNeedsThePasswordStepInTheSameSession()
    {
        var u = await app.NewUserAsync();
        var stranger = app.NewClient();   // knows the user id but never passed the password step
        var r = await stranger.PostAsJsonAsync("/api/auth/mfa/totp/verify", new { userId = u.UserId, code = TestApp.TotpNow(u.TotpKey) });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        var setup = await stranger.PostAsJsonAsync("/api/auth/mfa/totp/setup", new { userId = u.UserId });
        Assert.Equal(HttpStatusCode.Unauthorized, setup.StatusCode);
    }

    [Fact]
    public async Task PasswordAloneCannotReplaceAnEnrolledFactor()
    {
        var u = await app.NewUserAsync();
        var c = app.NewClient();
        await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = false });
        var setup = await c.PostAsJsonAsync("/api/auth/mfa/totp/setup", new { userId = u.UserId });
        Assert.Equal(HttpStatusCode.Unauthorized, setup.StatusCode);
        var passkey = await c.PostAsJsonAsync("/api/auth/passkey/register/begin", new { userId = u.UserId });
        Assert.Equal(HttpStatusCode.Unauthorized, passkey.StatusCode);
    }

    [Fact]
    public async Task RecoveryCodesWorkOnce()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(10, u.RecoveryCodes.Length);
        async Task<HttpStatusCode> TryCode(string code)
        {
            var c = app.NewClient();
            await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = false });
            return (await c.PostAsJsonAsync("/api/auth/mfa/recovery/verify", new { userId = u.UserId, code })).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await TryCode(u.RecoveryCodes[0]));
        Assert.Equal(HttpStatusCode.Unauthorized, await TryCode(u.RecoveryCodes[0]));
        var status = await Json(await u.Client.GetAsync("/api/auth/mfa/status"));
        Assert.Equal(9, status.GetProperty("recoveryCodesLeft").GetInt32());
    }

    [Fact]
    public async Task SecretsAreNotStoredInTheClear()
    {
        var u = await app.NewUserAsync();
        var tokens = await app.WithDb(db => db.UserTokens.Where(t => t.UserId == u.UserId).ToListAsync());
        Assert.NotEmpty(tokens);
        Assert.All(tokens, t => Assert.StartsWith("v1.", t.Value));
        var compactKey = u.TotpKey.Replace(" ", "").ToUpperInvariant();
        Assert.DoesNotContain(tokens, t => t.Value!.Contains(compactKey));
        var refresh = await app.WithDb(db => db.RefreshTokens.Where(r => r.UserId == u.UserId).Select(r => r.TokenHash).ToListAsync());
        Assert.All(refresh, h => Assert.Equal(64, h.Length));
    }

    private static string RefreshCookie(HttpResponseMessage r) =>
        r.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("journal_refresh=")).Split(';')[0]["journal_refresh=".Length..];

    private async Task<HttpResponseMessage> RefreshWith(string cookie)
    {
        var raw = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        req.Headers.Add("Cookie", "journal_refresh=" + cookie);
        return await raw.SendAsync(req);
    }

    [Fact]
    public async Task RefreshRotatesAndAReplayEndsThatSessionOnly()
    {
        var u = await app.NewUserAsync();
        var other = app.NewClient();   // the same user on a second device
        await other.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = true });
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/api/auth/mfa/recovery/verify", new { userId = u.UserId, code = u.RecoveryCodes[1] })).StatusCode);

        var t1 = RefreshCookie(await u.Client.PostAsync("/api/auth/refresh", null));
        var r2 = await RefreshWith(t1);   // rotates t1 → t2
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        var t2 = RefreshCookie(r2);
        Assert.NotEqual(t1, t2);

        // Push t1's rotation outside the 60-second grace window, then replay it.
        await app.WithDb(db => db.RefreshTokens.Where(r => r.UserId == u.UserId && r.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTime.UtcNow.AddMinutes(-5))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshWith(t1)).StatusCode);
        Assert.Equal(1, await app.WithDb(db => db.AuditEvents.CountAsync(a => a.UserId == u.UserId && a.Event == "SESSION_REPLAY")));
        // That device's newer token is ended too…
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshWith(t2)).StatusCode);
        // …but the other device stays signed in.
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync("/api/auth/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task TwoTabsRefreshingTogetherBothSucceed()
    {
        var u = await app.NewUserAsync();
        var t1 = RefreshCookie(await u.Client.PostAsync("/api/auth/refresh", null));
        Assert.Equal(HttpStatusCode.OK, (await RefreshWith(t1)).StatusCode);   // tab A rotates t1
        Assert.Equal(HttpStatusCode.OK, (await RefreshWith(t1)).StatusCode);   // tab B, same moment, same cookie
    }

    [Fact]
    public async Task SignOutEverywhereEndsAccessTokensImmediately()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync("/api/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsync("/api/auth/logout-all", null)).StatusCode);
        await Task.Delay(TimeSpan.FromSeconds(21));   // the security-stamp cache lives 20 s
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.GetAsync("/api/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task ChangingThePasswordSignsOutOtherSessions()
    {
        var u = await app.NewUserAsync();
        var r = await u.Client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = u.Password, newPassword = "an even better passphrase" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
        var c = app.NewClient();
        var old = await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = false });
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
    }

    [Fact]
    public async Task WeakPasswordsAndBadUsernamesAreRefused()
    {
        var c = app.NewClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/register", new { userName = "okname" + Guid.NewGuid().ToString("N")[..5], password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/register", new { userName = "no spaces allowed", password = "long enough passphrase" })).StatusCode);
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/auth/register", new { userName = u.UserName, password = "long enough passphrase" })).StatusCode);
    }

    [Fact]
    public async Task SensitiveChangesNeedAFreshIdentityCheck()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/auth/mfa/recovery/regenerate", new { reauthToken = "made-up" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/auth/confirm-identity", new { password = "wrong password!" })).StatusCode);
        var token = await TestApp.ReauthAsync(u);
        var ok = await u.Client.PostAsJsonAsync("/api/auth/mfa/recovery/regenerate", new { reauthToken = token });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        // Single use.
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/auth/mfa/recovery/regenerate", new { reauthToken = token })).StatusCode);
    }

    [Fact]
    public async Task CannotRemoveTheOnlySecondFactor()
    {
        var u = await app.NewUserAsync();
        var token = await TestApp.ReauthAsync(u);
        var r = await u.Client.PostAsJsonAsync("/api/auth/mfa/totp/remove", new { reauthToken = token });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }

    [Fact]
    public async Task ReplacingTheAuthenticatorKeepsTheOldOneUntilConfirmed()
    {
        var u = await app.NewUserAsync();
        var setup = await Json(await u.Client.PostAsJsonAsync("/api/auth/mfa/totp/reset-setup", new { reauthToken = await TestApp.ReauthAsync(u) }));
        var newKey = setup.GetProperty("sharedKey").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/auth/mfa/totp/reset-enroll", new { code = "123456" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsJsonAsync("/api/auth/mfa/totp/reset-enroll", new { code = TestApp.TotpNow(newKey) })).StatusCode);
        var c = app.NewClient();
        await c.PostAsJsonAsync("/api/auth/login", new { userName = u.UserName, password = u.Password, rememberMe = false });
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/mfa/totp/verify", new { userId = u.UserId, code = TestApp.TotpNow(newKey) })).StatusCode);
    }

    [Fact]
    public async Task ApiNeedsSignIn()
    {
        var c = app.NewClient();
        foreach (var url in new[] { "/api/entries", "/api/settings", "/api/tags", "/api/search?q=x", "/api/export", "/api/ai/status" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(url)).StatusCode);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.jwt");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/entries")).StatusCode);
    }

    [Fact]
    public async Task SessionsCanBeListedAndEnded()
    {
        var u = await app.NewUserAsync();
        var list = await Json(await u.Client.GetAsync("/api/auth/sessions"));
        var mine = list.EnumerateArray().Single();
        Assert.True(mine.GetProperty("current").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync($"/api/auth/sessions/{mine.GetProperty("id").GetString()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task HealthAndSecurityHeaders()
    {
        var r = await app.NewClient().GetAsync("/api/system/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-store", r.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task AccountDeletionRemovesEverything()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-01-01", new { content = "bye", baseVersion = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/account/delete", new { reauthToken = await TestApp.ReauthAsync(u), confirmUserName = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/account/delete", new { reauthToken = "x", confirmUserName = u.UserName })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsJsonAsync("/api/account/delete", new { reauthToken = await TestApp.ReauthAsync(u), confirmUserName = u.UserName })).StatusCode);
        Assert.Equal(0, await app.WithDb(db => db.Entries.CountAsync(e => e.UserId == u.UserId)));
        Assert.Equal(0, await app.WithDb(db => db.Users.CountAsync(x => x.Id == u.UserId)));
    }
}
