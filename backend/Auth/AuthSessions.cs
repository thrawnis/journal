using Journal.Data;
using Journal.Models;
using Journal.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Journal.Auth;

public record TokenResponse(string AccessToken, DateTime ExpiresAt, string Role, string UserName);

/// <summary>
/// Issues and rotates sessions. Refresh tokens live in an httpOnly,
/// SameSite=Strict cookie; only their SHA-256 hash is stored. Each refresh
/// rotates the token; a token replayed after the 60-second grace window ends
/// its whole family (that one device's sign-in), leaving other devices alone.
/// </summary>
public class AuthSessions(AppDbContext db, JwtService jwt, UserManager<ApplicationUser> users, AuditService audit)
{
    public const string Cookie = "journal_refresh";
    public const int RememberMeDays = 60;
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    public static System.Linq.Expressions.Expression<Func<RefreshToken, bool>> StillUsable =>
        r => !r.IsRevoked || r.RevokedAt > DateTime.UtcNow - Grace;

    public static void RevokeOutright(RefreshToken t)
    {
        t.IsRevoked = true;
        t.RevokedAt = DateTime.UtcNow - Grace - TimeSpan.FromMinutes(1);
    }

    public async Task<string> RoleOf(ApplicationUser user) =>
        (await users.GetRolesAsync(user)).Contains(Roles.Admin) ? Roles.Admin : Roles.Standard;

    public async Task<TokenResponse> IssueAsync(HttpContext http, ApplicationUser user, bool rememberMe, string method)
    {
        var role = await RoleOf(user);
        var family = Guid.NewGuid().ToString();
        var (access, expiry) = jwt.GenerateAccessToken(user, role, family);
        var token = Hashing.NewToken();
        var expires = DateTime.UtcNow.AddDays(rememberMe ? RememberMeDays : 1);
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TokenHash = Hashing.Sha256(token), ExpiresAt = expires,
            FamilyId = family, Persistent = rememberMe,
            Device = DeviceName.From(http.Request.Headers.UserAgent.ToString()),
        });
        await db.SaveChangesAsync();
        SetCookie(http, token, rememberMe ? expires : null);
        await audit.LogAsync(user.Id, "SIGN_IN", method);
        return new TokenResponse(access, expiry, role, user.UserName!);
    }

    public enum RefreshOutcome { Ok, Invalid }

    public async Task<(RefreshOutcome, TokenResponse?)> RefreshAsync(HttpContext http)
    {
        var value = http.Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(value)) return (RefreshOutcome.Invalid, null);
        var hash = Hashing.Sha256(value);
        var stored = await db.RefreshTokens.Include(r => r.User).FirstOrDefaultAsync(r => r.TokenHash == hash);
        if (stored is null || stored.ExpiresAt < DateTime.UtcNow) return (RefreshOutcome.Invalid, null);

        if (stored.IsRevoked)
        {
            if (DateTime.UtcNow - (stored.RevokedAt ?? DateTime.MinValue) > Grace)
            {
                await db.RefreshTokens.Where(r => r.UserId == stored.UserId && r.FamilyId == stored.FamilyId).Where(StillUsable).ForEachAsync(RevokeOutright);
                await db.SaveChangesAsync();
                await audit.LogAsync(stored.UserId, "SESSION_REPLAY", "A used sign-in token was presented again; that device was signed out.");
                http.Response.Cookies.Delete(Cookie);
                return (RefreshOutcome.Invalid, null);
            }
        }
        else
        {
            stored.IsRevoked = true;
            stored.RevokedAt = DateTime.UtcNow;
        }

        var user = stored.User;
        if (await users.IsLockedOutAsync(user) && user.LockoutEnd > DateTimeOffset.UtcNow.AddYears(50))
            return (RefreshOutcome.Invalid, null);   // disabled account

        var role = await RoleOf(user);
        var (access, expiry) = jwt.GenerateAccessToken(user, role, stored.FamilyId);
        var next = Hashing.NewToken();
        var expires = DateTime.UtcNow.AddDays(stored.Persistent ? RememberMeDays : 1);
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TokenHash = Hashing.Sha256(next), ExpiresAt = expires, FamilyId = stored.FamilyId,
            Persistent = stored.Persistent, Device = stored.Device,
        });
        var cutoff = DateTime.UtcNow.AddDays(-7);
        db.RefreshTokens.RemoveRange(db.RefreshTokens.Where(r => r.UserId == user.Id && (r.ExpiresAt < cutoff || (r.IsRevoked && r.RevokedAt < cutoff))));
        await db.SaveChangesAsync();
        SetCookie(http, next, stored.Persistent ? expires : null);
        return (RefreshOutcome.Ok, new TokenResponse(access, expiry, role, user.UserName!));
    }

    public async Task RevokeAllAsync(string userId)
    {
        await db.RefreshTokens.Where(r => r.UserId == userId).Where(StillUsable).ForEachAsync(RevokeOutright);
        await db.SaveChangesAsync();
        await db.PrivateUnlocks.Where(u => u.UserId == userId).ExecuteDeleteAsync();   // private journals hide again
    }

    public async Task RevokeCurrentAsync(HttpContext http, string userId)
    {
        var value = http.Request.Cookies[Cookie];
        if (!string.IsNullOrEmpty(value))
        {
            var hash = Hashing.Sha256(value);
            var current = await db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash && r.UserId == userId);
            if (current is not null)
            {
                await db.RefreshTokens.Where(r => r.UserId == userId && r.FamilyId == current.FamilyId).Where(StillUsable).ForEachAsync(RevokeOutright);
                await db.SaveChangesAsync();
                await db.PrivateUnlocks.Where(u => u.UserId == userId && u.FamilyId == current.FamilyId).ExecuteDeleteAsync();
            }
        }
        http.Response.Cookies.Delete(Cookie);
    }

    public string? CurrentFamily(HttpContext http)
    {
        var value = http.Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(value)) return null;
        var hash = Hashing.Sha256(value);
        return db.RefreshTokens.Where(r => r.TokenHash == hash).Select(r => r.FamilyId).FirstOrDefault();
    }

    private static void SetCookie(HttpContext http, string token, DateTime? expires)
    {
        var o = new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/api/auth",
        };
        if (expires.HasValue) o.Expires = expires.Value;
        http.Response.Cookies.Append(Cookie, token, o);
    }

    // ── Re-authentication tokens (sensitive changes) ──
    public async Task<string> NewReauthTokenAsync(string userId)
    {
        var token = Hashing.NewToken(32);
        db.ReauthTokens.Add(new ReauthToken { UserId = userId, TokenHash = Hashing.Sha256(token), ExpiresAt = DateTime.UtcNow.AddMinutes(5) });
        await db.ReauthTokens.Where(t => t.UserId == userId && (t.IsUsed || t.ExpiresAt < DateTime.UtcNow)).ExecuteDeleteAsync();
        await db.SaveChangesAsync();
        return token;
    }

    public async Task<bool> ConsumeReauthAsync(string userId, string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var hash = Hashing.Sha256(token);
        var stored = await db.ReauthTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.UserId == userId && !t.IsUsed && t.ExpiresAt > DateTime.UtcNow);
        if (stored is null) return false;
        stored.IsUsed = true;
        await db.SaveChangesAsync();
        return true;
    }
}
