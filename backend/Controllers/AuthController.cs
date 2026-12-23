using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Fido2NetLib;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

public record RegisterRequest(string UserName, string Password, string? TimeZoneId);
public record LoginRequest(string UserName, string Password, bool RememberMe);
public record CodeRequest(string UserId, string Code);
public record UserIdRequest(string UserId);
public record PasskeyRegisterCompleteRequest(string UserId, string AttestationResponseJson, string? DeviceName);
public record PasskeyLoginCompleteRequest(string UserId, string AssertionResponseJson);
public record PasskeySigninBeginRequest(bool RememberMe);
public record PasskeySigninCompleteRequest(string AssertionResponseJson);
public record PasskeyAddCompleteRequest(string AttestationResponseJson, string? DeviceName);
public record RenameRequest(string? Name);
public record ReauthRequest(string? ReauthToken);
public record ReauthCodeRequest(string? ReauthToken, string Code);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record ConfirmIdentityRequest(string? Password, string? TotpCode, string? AssertionResponseJson);
public record AppLockRequest(int Minutes, string? ReauthToken);

/// <summary>
/// Sign-up and sign-in. Password + a second factor (passkey by default, or an
/// authenticator app; recovery codes as the last resort), or a passkey alone.
/// The password step leaves a short-lived server session marker that every
/// second-factor endpoint requires, so knowing a user id is never enough.
/// </summary>
[ApiController]
[Route("api/auth")]
[EnableRateLimiting("auth")]
[TypeFilter(typeof(PasskeyOriginFilter))]
public partial class AuthController(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    RoleManager<IdentityRole> roles,
    AuthSessions sessions,
    PasskeyService passkeys,
    EncryptionService encryption,
    AppDbContext db,
    AuditService audit,
    UrlEncoder urlEncoder,
    IConfiguration config,
    IMemoryCache cache,
    PasskeyRelyingParty relyingParty,
    OidcClient oidc,
    ILogger<AuthController> log) : ApiControllerBase
{
    private const string MfaUserKey = "mfaUserId", RememberKey = "rememberMe";

    [GeneratedRegex(@"^[A-Za-z0-9._-]{3,32}$")] private static partial Regex UserNamePattern();

    /// <summary>open | first-only (default: only the first account, who becomes admin) | closed</summary>
    private string RegistrationMode => (config["Registration:Mode"] ?? "first-only").Trim().ToLowerInvariant();

    private async Task<bool> RegistrationOpenAsync() => RegistrationMode switch
    {
        "open" => true,
        "closed" => false,
        _ => !await db.Users.AnyAsync(),
    };

    /// <summary>
    /// What the sign-in pages need to know. <paramref name="origin"/> is the address the page is open at
    /// (the browser's location.origin), so the page can say up front whether passkeys work there and why not.
    /// </summary>
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig([FromQuery] string? origin = null)
    {
        relyingParty.Resolve(origin ?? PasskeyRelyingParty.RequestOrigin(Request), out var problem);
        return Ok(new
        {
            registrationOpen = await RegistrationOpenAsync(), passkeysAvailable = problem is null, passkeyProblem = problem,
            sso = oidc.Options.IsConfigured ? new { name = oidc.Options.Name } : null,
        });
    }

    // ── Registration ─────────────────────────────────────────────────────────

    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        if (!await RegistrationOpenAsync()) return StatusCode(403, new { message = "New accounts can't be created on this server. Ask its owner." });
        var name = (request.UserName ?? "").Trim();
        if (!UserNamePattern().IsMatch(name))
            return Problem400("Usernames are 3–32 characters: letters, numbers, dots, dashes and underscores.");
        if (await users.FindByNameAsync(name) is not null)
            return Conflict(new { message = "That username is taken." });

        var first = !await db.Users.AnyAsync();
        var user = new ApplicationUser
        {
            UserName = name,
            EncryptedDataKey = encryption.NewWrappedKey(),
            TimeZoneId = UserClock.IsValidTimeZone(request.TimeZoneId) ? request.TimeZoneId : null,
        };
        var result = await users.CreateAsync(user, request.Password ?? "");
        if (!result.Succeeded) return Problem400(string.Join(" ", result.Errors.Select(e => e.Description)));

        foreach (var r in new[] { Roles.Admin, Roles.Standard })
            if (!await roles.RoleExistsAsync(r)) await roles.CreateAsync(new IdentityRole(r));
        await users.AddToRoleAsync(user, first ? Roles.Admin : Roles.Standard);
        await audit.LogAsync(user.Id, "REGISTER");

        HttpContext.Session.SetString(MfaUserKey, user.Id);
        HttpContext.Session.SetString(RememberKey, "0");
        return Ok(new { userId = user.Id, requiresMfaSetup = true });
    }

    // ── Sign in, step 1: password ────────────────────────────────────────────

    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var user = await users.FindByNameAsync((request.UserName ?? "").Trim());
        if (user is null)
        {
            // Same work and answer as a wrong password, so usernames can't be probed by timing.
            users.PasswordHasher.HashPassword(new ApplicationUser(), request.Password ?? "");
            return Unauthorized(new { message = "Wrong username or password." });
        }
        var check = await signIn.CheckPasswordSignInAsync(user, request.Password ?? "", lockoutOnFailure: true);
        if (check.IsLockedOut)
        {
            await audit.LogAsync(user.Id, "LOCKED_OUT");
            return StatusCode(429, new { message = "Too many attempts. Try again in 15 minutes." });
        }
        if (!check.Succeeded)
        {
            await audit.LogAsync(user.Id, "SIGN_IN_FAILED", "password");
            return Unauthorized(new { message = "Wrong username or password." });
        }

        HttpContext.Session.SetString(MfaUserKey, user.Id);
        HttpContext.Session.SetString(RememberKey, request.RememberMe ? "1" : "0");
        if (!user.MfaEnrolled) return Ok(new { requiresMfaSetup = true, userId = user.Id });

        var hasPasskey = await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id);
        var recovery = await users.CountRecoveryCodesAsync(user);
        return Ok(new { requiresMfa = true, userId = user.Id, methods = new { passkey = hasPasskey, totp = user.TotpEnrolled, recovery = recovery > 0 } });
    }

    private bool StepAuthorized(string? userId) => !string.IsNullOrEmpty(userId) && HttpContext.Session.GetString(MfaUserKey) == userId;
    private bool Remember => HttpContext.Session.GetString(RememberKey) == "1";

    private async Task<IActionResult> FinishAsync(ApplicationUser user, string method)
    {
        await users.ResetAccessFailedCountAsync(user);
        var tokens = await sessions.IssueAsync(HttpContext, user, Remember, method);
        HttpContext.Session.Remove(MfaUserKey);
        return Ok(tokens);
    }

    private ObjectResult LockedOut() => StatusCode(429, new { message = "Too many attempts. Try again in 15 minutes." });

    // ── Authenticator app (TOTP) ─────────────────────────────────────────────

    [HttpPost("mfa/totp/setup")]
    public async Task<IActionResult> TotpSetup(UserIdRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        // Once enrolled, a password alone must never be enough to set up a new factor.
        if (user.MfaEnrolled) return Unauthorized(new { message = "Two-step sign-in is already set up." });
        await users.ResetAuthenticatorKeyAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user);
        return Ok(new { sharedKey = FormatKey(key!), authenticatorUri = TotpUri(user.UserName!, key!) });
    }

    [HttpPost("mfa/totp/enroll")]
    public async Task<IActionResult> TotpEnroll(CodeRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (user.MfaEnrolled) return Unauthorized(new { message = "Two-step sign-in is already set up." });
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        if (!await VerifyTotpAsync(user, request.Code))
        {
            await users.AccessFailedAsync(user);
            return BadRequest(new { message = "That code isn't right. Check the time on your phone and try again." });
        }
        user.TotpEnrolled = true;
        user.MfaEnrolled = true;
        await users.UpdateAsync(user);
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await audit.LogAsync(user.Id, "MFA_ADDED", "authenticator app");
        var result = await FinishAsync(user, "password+totp") as OkObjectResult;
        return Ok(new { tokens = result!.Value, recoveryCodes = codes });
    }

    [HttpPost("mfa/totp/verify")]
    public async Task<IActionResult> TotpVerify(CodeRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (!user.TotpEnrolled) return BadRequest(new { message = "No authenticator app is set up for this account." });
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        if (!await VerifyTotpAsync(user, request.Code))
        {
            await users.AccessFailedAsync(user);
            await audit.LogAsync(user.Id, "SIGN_IN_FAILED", "authenticator code");
            return Unauthorized(new { message = "That code isn't right or has expired." });
        }
        return await FinishAsync(user, "password+totp");
    }

    [HttpPost("mfa/recovery/verify")]
    public async Task<IActionResult> RecoveryVerify(CodeRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        var code = (request.Code ?? "").Replace(" ", "").Trim();
        var ok = code.Length > 0 && (await users.RedeemTwoFactorRecoveryCodeAsync(user, code)).Succeeded;
        if (!ok)
        {
            await users.AccessFailedAsync(user);
            await audit.LogAsync(user.Id, "SIGN_IN_FAILED", "recovery code");
            return Unauthorized(new { message = "That recovery code isn't valid (each one works only once)." });
        }
        var left = await users.CountRecoveryCodesAsync(user);
        await audit.LogAsync(user.Id, "RECOVERY_CODE_USED", $"{left} left");
        return await FinishAsync(user, "password+recovery-code");
    }

    private async Task<bool> VerifyTotpAsync(ApplicationUser user, string? code)
    {
        var c = (code ?? "").Replace(" ", "").Trim();
        if (c.Length != 6) return false;
        // A code is valid for about 90 seconds; once used it can't be replayed by someone who saw it.
        var used = "totp-used:" + user.Id + ":" + c;
        if (cache.TryGetValue(used, out _)) return false;
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, c)) return false;
        cache.Set(used, true, TimeSpan.FromMinutes(3));
        return true;
    }

    // ── Passkeys: first-time setup and sign-in step 2 ────────────────────────

    [HttpPost("passkey/register/begin")]
    public async Task<IActionResult> PasskeyRegisterBegin(UserIdRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (user.MfaEnrolled) return Unauthorized(new { message = "Two-step sign-in is already set up." });
        var options = await passkeys.BeginRegistrationAsync(user);
        HttpContext.Session.SetString("passkeyRegOptions", options);
        return Content(options, "application/json");
    }

    [HttpPost("passkey/register/complete")]
    public async Task<IActionResult> PasskeyRegisterComplete(PasskeyRegisterCompleteRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (user.MfaEnrolled) return Unauthorized(new { message = "Two-step sign-in is already set up." });
        var options = HttpContext.Session.GetString("passkeyRegOptions");
        if (options is null) return BadRequest(new { message = "Passkey setup timed out. Please try again." });
        HttpContext.Session.Remove("passkeyRegOptions");

        UserPasskeyCredential cred;
        try { cred = await passkeys.CompleteRegistrationAsync(user, request.AttestationResponseJson, options, request.DeviceName); }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            log.LogWarning("Passkey registration failed: {Error}", ex.Message);
            return BadRequest(new { message = "The passkey couldn't be verified. Please try again." });
        }
        db.PasskeyCredentials.Add(cred);
        user.MfaEnrolled = true;
        await users.UpdateAsync(user);
        await db.SaveChangesAsync();
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await audit.LogAsync(user.Id, "MFA_ADDED", "passkey");
        var result = await FinishAsync(user, "password+passkey") as OkObjectResult;
        return Ok(new { tokens = result!.Value, recoveryCodes = codes });
    }

    [HttpPost("passkey/login/begin")]
    public async Task<IActionResult> PasskeyLoginBegin(UserIdRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        if (!await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id))
            return BadRequest(new { message = "No passkey is set up for this account." });
        var options = await passkeys.BeginAuthenticationAsync(user);
        HttpContext.Session.SetString("passkeyAuthOptions", options);
        return Content(options, "application/json");
    }

    [HttpPost("passkey/login/complete")]
    public async Task<IActionResult> PasskeyLoginComplete(PasskeyLoginCompleteRequest request)
    {
        if (!StepAuthorized(request.UserId)) return Unauthorized(new { message = "Please sign in again." });
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        var options = HttpContext.Session.GetString("passkeyAuthOptions");
        if (options is null) return BadRequest(new { message = "Passkey sign-in timed out. Please try again." });
        HttpContext.Session.Remove("passkeyAuthOptions");
        try { await passkeys.CompleteAuthenticationAsync(user, request.AssertionResponseJson, options); }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            log.LogWarning("Passkey sign-in failed: {Error}", ex.Message);
            await users.AccessFailedAsync(user);
            await audit.LogAsync(user.Id, "SIGN_IN_FAILED", "passkey");
            return Unauthorized(new { message = "That passkey couldn't be verified for this account." });
        }
        await db.SaveChangesAsync();
        return await FinishAsync(user, "password+passkey");
    }

    // ── Passwordless (passkey only) ──────────────────────────────────────────

    [HttpPost("passkey/signin/begin")]
    public IActionResult PasskeySigninBegin(PasskeySigninBeginRequest? request)
    {
        HttpContext.Session.SetString(RememberKey, request?.RememberMe == true ? "1" : "0");
        var options = passkeys.BeginPasswordlessAuthentication();
        HttpContext.Session.SetString("passkeySigninOptions", options);
        return Content(options, "application/json");
    }

    [HttpPost("passkey/signin/complete")]
    public async Task<IActionResult> PasskeySigninComplete(PasskeySigninCompleteRequest request)
    {
        var options = HttpContext.Session.GetString("passkeySigninOptions");
        if (options is null) return BadRequest(new { message = "Passkey sign-in timed out. Please try again." });
        HttpContext.Session.Remove("passkeySigninOptions");
        UserPasskeyCredential cred;
        try { cred = await passkeys.CompletePasswordlessAuthenticationAsync(request.AssertionResponseJson, options); }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            log.LogWarning("Passwordless sign-in failed: {Error}", ex.Message);
            return Unauthorized(new { message = "That passkey couldn't be verified. Try again, or sign in with your username and password." });
        }
        var user = cred.User;
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        await db.SaveChangesAsync();
        return await FinishAsync(user, "passkey");
    }

    // ── Session ──────────────────────────────────────────────────────────────

    [HttpPost("refresh")]
    [DisableRateLimiting]
    public async Task<IActionResult> Refresh()
    {
        var (outcome, tokens) = await sessions.RefreshAsync(HttpContext);
        return outcome switch
        {
            AuthSessions.RefreshOutcome.Ok => Ok(tokens),
            AuthSessions.RefreshOutcome.Locked => StatusCode(423, new { message = "Journal is locked. Confirm it's you to open it.", code = "locked" }),
            _ => Unauthorized(new { message = "Please sign in." }),
        };
    }

    // ── App lock ─────────────────────────────────────────────────────────────

    /// <summary>The app is being used (sent at most once a minute while the person is active), so the lock's clock starts again.</summary>
    [HttpPost("active")]
    [Authorize]
    [DisableRateLimiting]
    public async Task<IActionResult> Active()
    {
        var family = User.FindFirst(JwtService.FamilyClaim)?.Value;
        var user = await users.FindByIdAsync(UserId);
        if (user is null || family is null) return Unauthorized();
        await sessions.MarkActiveAsync(user, family);
        return NoContent();
    }

    /// <summary>For the lock screen: who is signed in here, and how they can confirm it's them. Uses the sign-in cookie, not a token.</summary>
    [HttpPost("unlock/methods")]
    public async Task<IActionResult> UnlockMethods()
    {
        var current = await sessions.CurrentAsync(HttpContext);
        if (current is null) return Unauthorized(new { message = "Please sign in." });
        var user = current.User;
        return Ok(new { userName = user.UserName, passkey = await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id), totp = user.TotpEnrolled });
    }

    [HttpPost("unlock/passkey")]
    public async Task<IActionResult> UnlockPasskeyBegin()
    {
        var current = await sessions.CurrentAsync(HttpContext);
        if (current is null) return Unauthorized(new { message = "Please sign in." });
        if (!await db.PasskeyCredentials.AnyAsync(c => c.UserId == current.UserId)) return Problem400("No passkey is set up.");
        var options = await passkeys.BeginAuthenticationAsync(current.User);
        HttpContext.Session.SetString($"unlockOptions:{current.UserId}", options);
        return Content(options, "application/json");
    }

    /// <summary>Signs out from the lock screen (no access token there): ends the sign-in the cookie belongs to.</summary>
    [HttpPost("unlock/sign-out")]
    public async Task<IActionResult> UnlockSignOut()
    {
        var current = await sessions.CurrentAsync(HttpContext);
        if (current is null) { HttpContext.Response.Cookies.Delete(AuthSessions.Cookie); return NoContent(); }
        await sessions.RevokeCurrentAsync(HttpContext, current.UserId);
        await audit.LogAsync(current.UserId, "SIGN_OUT");
        return NoContent();
    }

    /// <summary>Opens a locked app: a passkey, authenticator code or password for the account signed in here, then fresh tokens.</summary>
    [HttpPost("unlock")]
    public async Task<IActionResult> Unlock(ConfirmIdentityRequest request)
    {
        var current = await sessions.CurrentAsync(HttpContext);
        if (current is null) return Unauthorized(new { message = "Please sign in." });
        var failed = await CheckIdentityAsync(current.User, request, $"unlockOptions:{current.UserId}");
        if (failed is not null) return failed;
        await sessions.UnlockAsync(current);
        var (outcome, tokens) = await sessions.RefreshAsync(HttpContext);
        return outcome == AuthSessions.RefreshOutcome.Ok ? Ok(tokens) : Unauthorized(new { message = "Please sign in." });
    }

    /// <summary>Turns the app lock on or off, or changes how long away locks it. Needs a fresh identity check.</summary>
    [HttpPut("app-lock")]
    [Authorize]
    public async Task<IActionResult> SetAppLock(AppLockRequest request)
    {
        if (!AuthSessions.AppLockChoices.Contains(request.Minutes)) return Problem400("Choose one of the offered times.");
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        if (!await sessions.ConsumeReauthAsync(user.Id, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        user.AppLockMinutes = request.Minutes;
        await users.UpdateAsync(user);
        // Starting now: the sign-in being used isn't locked by time that passed before the lock was on.
        var family = User.FindFirst(JwtService.FamilyClaim)?.Value;
        if (family is not null) await db.RefreshTokens.Where(r => r.UserId == user.Id && r.FamilyId == family && !r.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ActiveAt, DateTime.UtcNow));
        await audit.LogAsync(user.Id, request.Minutes > 0 ? "APP_LOCK_ON" : "APP_LOCK_OFF", request.Minutes > 0 ? $"{request.Minutes} min" : null);
        return Ok(new { appLockMinutes = user.AppLockMinutes });
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        await sessions.RevokeCurrentAsync(HttpContext, UserId);
        await audit.LogAsync(UserId, "SIGN_OUT");
        return NoContent();
    }

    [HttpPost("logout-all")]
    [Authorize]
    public async Task<IActionResult> LogoutAll()
    {
        await sessions.RevokeAllAsync(UserId);
        var user = await users.FindByIdAsync(UserId);
        if (user is not null) await users.UpdateSecurityStampAsync(user);   // access tokens stop working too
        await audit.LogAsync(UserId, "SIGN_OUT_EVERYWHERE");
        Response.Cookies.Delete(AuthSessions.Cookie, new CookieOptions { Path = "/api/auth" });
        return NoContent();
    }

    [HttpGet("sessions")]
    [Authorize]
    public async Task<IActionResult> Sessions()
    {
        var current = sessions.CurrentFamily(HttpContext);
        var live = await db.RefreshTokens.AsNoTracking()
            .Where(r => r.UserId == UserId && !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow)
            .ToListAsync();
        var families = await db.RefreshTokens.AsNoTracking().Where(r => r.UserId == UserId)
            .GroupBy(r => r.FamilyId).Select(g => new { family = g.Key, started = g.Min(r => r.CreatedAt) }).ToListAsync();
        return Ok(live.Select(r => new
        {
            id = r.FamilyId,
            device = r.Device ?? "Unknown device",
            signedInAt = families.FirstOrDefault(f => f.family == r.FamilyId)?.started ?? r.CreatedAt,
            lastActiveAt = r.CreatedAt,
            current = r.FamilyId == current,
        }).OrderByDescending(s => s.lastActiveAt));
    }

    [HttpDelete("sessions/{familyId}")]
    [Authorize]
    public async Task<IActionResult> EndSession(string familyId)
    {
        await db.RefreshTokens.Where(r => r.UserId == UserId && r.FamilyId == familyId).Where(AuthSessions.StillUsable).ForEachAsync(AuthSessions.RevokeOutright);
        await db.SaveChangesAsync();
        await db.PrivateUnlocks.Where(u => u.UserId == UserId && u.FamilyId == familyId).ExecuteDeleteAsync();
        await audit.LogAsync(UserId, "SESSION_ENDED");
        return NoContent();
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword ?? "", request.NewPassword ?? "");
        if (!result.Succeeded) return Problem400(string.Join(" ", result.Errors.Select(e => e.Description)));
        await sessions.RevokeAllAsync(user.Id);
        await audit.LogAsync(user.Id, "PASSWORD_CHANGED");
        Response.Cookies.Delete(AuthSessions.Cookie, new CookieOptions { Path = "/api/auth" });
        return Ok(new { message = "Password changed. Please sign in again on all your devices." });
    }

    // ── Identity check before sensitive changes ──────────────────────────────

    [HttpPost("confirm-identity/passkey")]
    [Authorize]
    public async Task<IActionResult> ConfirmIdentityPasskeyBegin()
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        if (!await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id)) return Problem400("No passkey is set up.");
        var options = await passkeys.BeginAuthenticationAsync(user);
        HttpContext.Session.SetString($"reauthOptions:{user.Id}", options);
        return Content(options, "application/json");
    }

    [HttpPost("confirm-identity")]
    [Authorize]
    public async Task<IActionResult> ConfirmIdentity(ConfirmIdentityRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        var failed = await CheckIdentityAsync(user, request, $"reauthOptions:{user.Id}");
        if (failed is not null) return failed;
        return Ok(new { reauthToken = await sessions.NewReauthTokenAsync(user.Id) });
    }

    /// <summary>Checks a password, authenticator code or passkey (begun under <paramref name="passkeyKey"/>): null when it matched.</summary>
    private async Task<IActionResult?> CheckIdentityAsync(ApplicationUser user, ConfirmIdentityRequest request, string passkeyKey)
    {
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        var ok = false;
        if (!string.IsNullOrEmpty(request.Password))
        {
            var check = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (check.IsLockedOut) return LockedOut();
            ok = check.Succeeded;
        }
        else if (!string.IsNullOrEmpty(request.TotpCode))
        {
            ok = user.TotpEnrolled && await VerifyTotpAsync(user, request.TotpCode);
            if (!ok) await users.AccessFailedAsync(user);
        }
        else if (!string.IsNullOrEmpty(request.AssertionResponseJson))
        {
            var options = HttpContext.Session.GetString(passkeyKey);
            HttpContext.Session.Remove(passkeyKey);
            if (options is not null)
            {
                try { await passkeys.CompleteAuthenticationAsync(user, request.AssertionResponseJson, options); await db.SaveChangesAsync(); ok = true; }
                catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException) { ok = false; }
            }
        }
        if (!ok) return Unauthorized(new { message = "That didn't match. Please try again." });
        return null;
    }

    // ── Security settings (signed in; changes need a fresh identity check) ────

    [HttpGet("mfa/status")]
    [Authorize]
    public async Task<IActionResult> MfaStatus()
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        var keys = await db.PasskeyCredentials.Where(c => c.UserId == user.Id).OrderBy(c => c.CreatedAt)
            .Select(c => new { id = c.Id, name = c.DeviceName, createdAt = c.CreatedAt, lastUsedAt = c.LastUsedAt }).ToListAsync();
        return Ok(new { mfaEnrolled = user.MfaEnrolled, totpEnrolled = user.TotpEnrolled, recoveryCodesLeft = await users.CountRecoveryCodesAsync(user), passkeys = keys, appLockMinutes = user.AppLockMinutes });
    }

    [HttpPost("passkeys/add/begin")]
    [Authorize]
    public async Task<IActionResult> PasskeyAddBegin(ReauthRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        if (!await sessions.ConsumeReauthAsync(user.Id, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        var options = await passkeys.BeginRegistrationAsync(user);
        HttpContext.Session.SetString($"passkeyAdd:{user.Id}", options);
        return Content(options, "application/json");
    }

    [HttpPost("passkeys/add/complete")]
    [Authorize]
    public async Task<IActionResult> PasskeyAddComplete(PasskeyAddCompleteRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        var options = HttpContext.Session.GetString($"passkeyAdd:{user.Id}");
        if (options is null) return BadRequest(new { message = "Adding the passkey timed out. Please start again." });
        HttpContext.Session.Remove($"passkeyAdd:{user.Id}");
        UserPasskeyCredential cred;
        try { cred = await passkeys.CompleteRegistrationAsync(user, request.AttestationResponseJson, options, request.DeviceName); }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            log.LogWarning("Passkey add failed: {Error}", ex.Message);
            return BadRequest(new { message = "The passkey couldn't be verified. Please try again." });
        }
        db.PasskeyCredentials.Add(cred);
        user.MfaEnrolled = true;
        await users.UpdateAsync(user);
        await db.SaveChangesAsync();
        await audit.LogAsync(user.Id, "MFA_ADDED", "passkey");
        return Ok(new { id = cred.Id });
    }

    [HttpPut("passkeys/{id:int}")]
    [Authorize]
    public async Task<IActionResult> PasskeyRename(int id, RenameRequest request)
    {
        var cred = await db.PasskeyCredentials.FirstOrDefaultAsync(c => c.Id == id && c.UserId == UserId);
        if (cred is null) return NotFound();
        var name = request.Name?.Trim();
        cred.DeviceName = string.IsNullOrEmpty(name) ? null : name[..Math.Min(name.Length, 100)];
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("passkeys/{id:int}/remove")]
    [Authorize]
    public async Task<IActionResult> PasskeyRemove(int id, ReauthRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        var cred = await db.PasskeyCredentials.FirstOrDefaultAsync(c => c.Id == id && c.UserId == user.Id);
        if (cred is null) return NotFound();
        var others = await db.PasskeyCredentials.CountAsync(c => c.UserId == user.Id && c.Id != id);
        if (others == 0 && !user.TotpEnrolled)
            return Conflict(new { message = "This is your only second step. Add another passkey or an authenticator app first." });
        if (!await sessions.ConsumeReauthAsync(user.Id, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        db.PasskeyCredentials.Remove(cred);
        await db.SaveChangesAsync();
        await users.UpdateSecurityStampAsync(user);
        await audit.LogAsync(user.Id, "MFA_REMOVED", "passkey");
        return NoContent();
    }

    [HttpPost("mfa/totp/reset-setup")]
    [Authorize]
    public async Task<IActionResult> TotpResetSetup(ReauthRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        if (!await sessions.ConsumeReauthAsync(user.Id, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        // A pending key, kept separately until the new code is confirmed: the old app keeps working until then.
        var key = Base32(System.Security.Cryptography.RandomNumberGenerator.GetBytes(20));
        HttpContext.Session.SetString($"pendingTotp:{user.Id}", key);
        return Ok(new { sharedKey = FormatKey(key), authenticatorUri = TotpUri(user.UserName!, key) });
    }

    [HttpPost("mfa/totp/reset-enroll")]
    [Authorize]
    public async Task<IActionResult> TotpResetEnroll(ReauthCodeRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        var key = HttpContext.Session.GetString($"pendingTotp:{user.Id}");
        if (key is null) return BadRequest(new { message = "Setup timed out. Please start again." });
        if (await users.IsLockedOutAsync(user)) return LockedOut();
        if (!Totp.Verify(key, request.Code))
        {
            await users.AccessFailedAsync(user);
            return BadRequest(new { message = "That code isn't right. Check the time on your phone and try again." });
        }
        HttpContext.Session.Remove($"pendingTotp:{user.Id}");
        await users.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "AuthenticatorKey", key);
        user.TotpEnrolled = true;
        user.MfaEnrolled = true;
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user);
        await audit.LogAsync(user.Id, "MFA_ADDED", "authenticator app");
        return Ok(new { totpEnrolled = true });
    }

    [HttpPost("mfa/totp/remove")]
    [Authorize]
    public async Task<IActionResult> TotpRemove(ReauthRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        if (!user.TotpEnrolled) return NoContent();
        if (!await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id))
            return Conflict(new { message = "The authenticator app is your only second step. Add a passkey first." });
        if (!await sessions.ConsumeReauthAsync(user.Id, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        await users.ResetAuthenticatorKeyAsync(user);
        user.TotpEnrolled = false;
        await users.UpdateAsync(user);
        await audit.LogAsync(user.Id, "MFA_REMOVED", "authenticator app");
        return NoContent();
    }

    [HttpPost("mfa/recovery/regenerate")]
    [Authorize]
    public async Task<IActionResult> RegenerateRecoveryCodes(ReauthRequest request)
    {
        var user = await users.FindByIdAsync(UserId);
        if (user is null) return Unauthorized();
        if (!await sessions.ConsumeReauthAsync(user.Id, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await audit.LogAsync(user.Id, "RECOVERY_CODES_RENEWED");
        return Ok(new { recoveryCodes = codes });
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private string TotpUri(string userName, string key)
    {
        var issuer = urlEncoder.Encode(config["App:Name"] ?? "Journal");
        return $"otpauth://totp/{issuer}:{urlEncoder.Encode(userName)}?secret={key}&issuer={issuer}&digits=6";
    }

    private static string FormatKey(string key) =>
        string.Join(" ", Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4)))).ToLowerInvariant();

    private static string Base32(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var sb = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b; bits += 8;
            while (bits >= 5) { sb.Append(alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; }
        }
        if (bits > 0) sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }
}
