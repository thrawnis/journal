using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Auth;
using Journal.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Integration;

/// <summary>The admin page: only for admins, counts and dates only, and account changes need an identity check.</summary>
[Collection("app")]
public class AdminTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<JsonElement>(); }

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> f)
    {
        using var scope = app.Services.CreateScope();
        return await f(scope.ServiceProvider);
    }

    /// <summary>A new user made an admin, with a fresh token that says so.</summary>
    private async Task<TestApp.User> AdminAsync()
    {
        var u = await app.NewUserAsync();
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await roles.RoleExistsAsync(Roles.Admin)) await roles.CreateAsync(new IdentityRole(Roles.Admin));
            var user = await users.FindByIdAsync(u.UserId);
            await users.RemoveFromRoleAsync(user!, Roles.Standard);
            await users.AddToRoleAsync(user!, Roles.Admin);
        }
        var tokens = await Json(await u.Client.PostAsync("/api/auth/refresh", null));
        u.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        return u;
    }

    [Fact]
    public async Task OnlyAdminsGetIn()
    {
        var u = await app.NewUserAsync();
        var isAdmin = await InScope(async sp => await sp.GetRequiredService<AuthSessions>().RoleOf((await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(u.UserId))!) == Roles.Admin);
        if (!isAdmin) Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.GetAsync("/api/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().GetAsync("/api/admin")).StatusCode);
    }

    [Fact]
    public async Task ShowsAccountsByNameOnlyAndTheServer()
    {
        var admin = await AdminAsync();
        var other = await app.NewUserAsync();
        await other.Client.PutAsJsonAsync("/api/entries/2026-11-01", new { content = "private words here", baseVersion = 0 });
        var r = await Json(await admin.Client.GetAsync("/api/admin"));
        var them = r.GetProperty("accounts").EnumerateArray().First(a => a.GetProperty("userName").GetString() == other.UserName);
        // Nothing about how they use their journal (when, how much) or sign in.
        Assert.Equal(["id", "locked", "role", "userName", "you"], them.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.False(r.GetProperty("ai").TryGetProperty("users", out _));
        Assert.False(them.GetProperty("you").GetBoolean());
        Assert.True(r.GetProperty("accounts").EnumerateArray().First(a => a.GetProperty("userName").GetString() == admin.UserName).GetProperty("you").GetBoolean());
        Assert.True(r.GetProperty("email").GetBoolean());
        Assert.Equal("open", r.GetProperty("registration").GetString());
        Assert.DoesNotContain("private words", r.GetRawText());
    }

    [Fact]
    public async Task ShowsHowAiRequestsWentToAdminsOnly()
    {
        var admin = await AdminAsync();
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.GetAsync("/api/admin/ai-log")).StatusCode);
        app.Services.GetRequiredService<Journal.Services.Ai.AiLog>().Begin("text", "test-model").End("failed", "The reply was empty.");
        var r = await Json(await admin.Client.GetAsync("/api/admin/ai-log"));
        Assert.True(r.GetProperty("failed").GetInt32() >= 1);
        var e = r.GetProperty("entries")[0];
        // How it went, and nothing about whose it was or what it was for.
        Assert.Equal(["at", "id", "kind", "model", "ms", "problem", "state", "status", "tokensIn", "tokensOut"], e.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("test-model", "failed", "The reply was empty."), (e.GetProperty("model").GetString(), e.GetProperty("state").GetString(), e.GetProperty("problem").GetString()));
    }

    [Fact]
    public async Task ResetsAnotherAccountsSecondFactorAfterAnIdentityCheck()
    {
        var admin = await AdminAsync();
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{other.UserId}/reset-mfa", new { reauthToken = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{admin.UserId}/reset-mfa", new { reauthToken = await TestApp.ReauthAsync(admin) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{other.UserId}/reset-mfa", new { reauthToken = await TestApp.ReauthAsync(admin) })).StatusCode);
        Assert.False(await app.WithDb(db => db.Users.Where(x => x.Id == other.UserId).Select(x => x.MfaEnrolled).FirstAsync()));
        // They're signed out, and it's in their activity.
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.Client.PostAsync("/api/auth/refresh", null)).StatusCode);
        Assert.True(await app.WithDb(db => db.AuditEvents.AnyAsync(a => a.UserId == other.UserId && a.Event == "ADMIN_RESET_MFA")));
    }

    [Fact]
    public async Task ResetsAPasswordAndUnlocks()
    {
        var admin = await AdminAsync();
        var other = await app.NewUserAsync();
        await InScope(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(other.UserId))!, DateTimeOffset.UtcNow.AddHours(1));
            return 0;
        });
        Assert.True((await Json(await admin.Client.GetAsync("/api/admin"))).GetProperty("accounts").EnumerateArray().First(a => a.GetProperty("id").GetString() == other.UserId).GetProperty("locked").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{other.UserId}/unlock", new { reauthToken = await TestApp.ReauthAsync(admin) })).StatusCode);
        Assert.False((await Json(await admin.Client.GetAsync("/api/admin"))).GetProperty("accounts").EnumerateArray().First(a => a.GetProperty("id").GetString() == other.UserId).GetProperty("locked").GetBoolean());

        var temp = (await Json(await admin.Client.PostAsJsonAsync($"/api/admin/users/{other.UserId}/reset-password", new { reauthToken = await TestApp.ReauthAsync(admin) })))
            .GetProperty("temporaryPassword").GetString()!;
        var login = await app.NewClient().PostAsJsonAsync("/api/auth/login", new { userName = other.UserName, password = temp });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task ChangesRegistrationAfterAnIdentityCheck()
    {
        var admin = await AdminAsync();
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PutAsJsonAsync("/api/admin/registration", new { mode = "sometimes", reauthToken = await TestApp.ReauthAsync(admin) })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.Client.PutAsJsonAsync("/api/admin/registration", new { mode = "closed", reauthToken = "x" })).StatusCode);
            (await admin.Client.PutAsJsonAsync("/api/admin/registration", new { mode = "closed", reauthToken = await TestApp.ReauthAsync(admin) })).EnsureSuccessStatusCode();
            var reg = await app.NewClient().PostAsJsonAsync("/api/auth/register", new { userName = "late_" + Guid.NewGuid().ToString("N")[..6], password = "correct horse battery", timeZoneId = "UTC" });
            Assert.Equal(HttpStatusCode.Forbidden, reg.StatusCode);
        }
        finally
        {
            await app.WithDb(db => db.ServerSettings.Where(s => s.Key == "registration-mode").ExecuteDeleteAsync());
        }
    }
}
