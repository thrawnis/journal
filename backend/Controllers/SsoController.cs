using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Journal.Controllers;

public record SsoBeginRequest(bool RememberMe);
public record SsoLinkDto(int Id, string? Name, DateTime CreatedAt, DateTime? LastUsedAt);

/// <summary>
/// Single sign-on through an OpenID Connect provider such as Authelia, as well as (never instead of) the password
/// sign-in. A provider account signs in only to the journal account it was linked to from Settings (after confirming
/// it's you); nobody is matched by name or email. The provider's own second factor counts: the sign-in is refused if
/// it reports only one factor (unless OIDC_REQUIRE_MFA is false).
///
/// A provider account nobody linked never signs in or makes an account by itself. It's remembered for a while (under the
/// <see cref="PendingCookie"/>), the person chooses to log in to their journal account or make one, and is then asked
/// whether to connect the two (<c>pending/link</c>, only on a journal sign-in made since).
///
/// The flow: <c>begin</c>/<c>link</c> remember it under a random cookie (SameSite=Lax, so it survives the provider's
/// redirect back), <c>callback</c> checks it and the provider's answer, then sends the browser to the app's /sso page,
/// which calls <c>finish</c> (same-site) to collect the sign-in.
/// </summary>
[ApiController]
[Route("api/auth/sso")]
[EnableRateLimiting("auth")]
public class SsoController(OidcClient oidc, PasskeyRelyingParty origins, AppDbContext db, UserManager<ApplicationUser> users,
    AuthSessions sessions, EncryptionService encryption, AuditService audit, IMemoryCache cache, ILogger<SsoController> log) : ApiControllerBase
{
    public const string Cookie = "journal_sso";
    public const string PendingCookie = "journal_sso_pending";
    public static readonly TimeSpan FlowLifetime = TimeSpan.FromMinutes(10), PendingLifetime = TimeSpan.FromMinutes(20);

    /// <summary>A provider sign-in that no journal account is connected to (yet).</summary>
    private sealed record Pending(OidcIdentity Who, DateTime At);
    private static string PendingKey(string cookie) => "sso-pending:" + Hashing.Sha256(cookie);

    private sealed class Flow
    {
        public required string State { get; init; }
        public required string Nonce { get; init; }
        public required string Verifier { get; init; }
        public required string RedirectUri { get; init; }
        public required string Origin { get; init; }
        /// <summary>Set when linking: whose account the provider account is being linked to.</summary>
        public string? LinkUserId { get; init; }
        public bool Remember { get; init; }
        // Filled in by the callback.
        public bool Called { get; set; }
        public string? SignInUserId { get; set; }
        /// <summary>The provider account, when no journal account is connected to it.</summary>
        public OidcIdentity? Unlinked { get; set; }
        public string? Error { get; set; }
        public string? ErrorCode { get; set; }
    }

    private static string FlowKey(string cookie) => "sso-flow:" + Hashing.Sha256(cookie);

    private OidcOptions O => oidc.Options;

    /// <summary>Whether SSO is set up, what to call it, and (signed in) the accounts linked to this one.</summary>
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Get()
    {
        var me = await db.Users.FirstAsync(u => u.Id == UserId);
        var key = encryption.Open(me.EncryptedDataKey);
        var links = await db.SsoLogins.Where(l => l.UserId == UserId).OrderBy(l => l.CreatedAt).ToListAsync();
        return Ok(new
        {
            configured = O.IsConfigured,
            name = O.Name,
            links = links.Select(l => new SsoLinkDto(l.Id, l.NameEncrypted is null ? null : key.Decrypt(l.NameEncrypted, Purpose.SsoName), l.CreatedAt, l.LastUsedAt)),
        });
    }

    /// <summary>Starts signing in with the provider: returns the address to send the browser to.</summary>
    [HttpPost("begin")]
    public Task<IActionResult> Begin(SsoBeginRequest request, CancellationToken ct) => StartAsync(null, request.RememberMe, ct);

    /// <summary>Starts linking a provider account to the signed-in account (needs a fresh identity check).</summary>
    [HttpPost("link")]
    [Authorize]
    public async Task<IActionResult> Link(ReauthRequest request, CancellationToken ct)
    {
        if (!O.IsConfigured) return Problem400("Single sign-on isn't set up on this server.");
        if (!await sessions.ConsumeReauthAsync(UserId, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        return await StartAsync(UserId, false, ct);
    }

    private async Task<IActionResult> StartAsync(string? linkUserId, bool remember, CancellationToken ct)
    {
        if (!O.IsConfigured) return Problem400("Single sign-on isn't set up on this server.");
        var origin = PasskeyRelyingParty.RequestOrigin(Request);
        if (origin is null || !origins.Origins.Contains(origin))
            return Problem400($"Single sign-on isn't set up for {origin ?? "this address"}. The server's owner needs to add it to APP_ORIGINS in .env "
                + "and to the redirect URIs of the journal's client in the sign-in provider.");
        var flow = new Flow
        {
            State = OidcClient.NewSecret(), Nonce = OidcClient.NewSecret(), Verifier = OidcClient.NewSecret(48),
            RedirectUri = origin + "/api/auth/sso/callback", Origin = origin, LinkUserId = linkUserId, Remember = remember,
        };
        string url;
        try { url = await oidc.AuthorizeUrlAsync(flow.RedirectUri, flow.State, flow.Nonce, flow.Verifier, ct); }
        catch (OidcException ex) { return StatusCode(502, new { message = ex.Message }); }

        var cookie = OidcClient.NewSecret();
        cache.Set(FlowKey(cookie), flow, FlowLifetime);
        Response.Cookies.Append(Cookie, cookie, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = origin.StartsWith("https://", StringComparison.Ordinal) || Request.IsHttps,
            Path = "/api/auth/sso", MaxAge = FlowLifetime, IsEssential = true,
        });
        return Ok(new { url });
    }

    /// <summary>Where the provider sends the browser back. Checks everything, then hands over to the app's /sso page.</summary>
    [HttpGet("callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, CancellationToken ct)
    {
        var cookie = Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(cookie) || !cache.TryGetValue(FlowKey(cookie), out Flow? flow) || flow is null)
            return Redirect("/sso?expired=1");   // a stale tab, another browser, or more than 10 minutes
        // A wrong or repeated state leaves the flow alone (whoever sent it can't spoil or replay a sign-in).
        if (flow.Called || string.IsNullOrEmpty(state) || !string.Equals(state, flow.State, StringComparison.Ordinal))
            return Redirect(flow.Origin + "/sso?expired=1");
        flow.Called = true;
        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
        {
            Fail(flow, error == "access_denied" ? "Signing in with " + O.Name + " was cancelled." : "The sign-in provider didn't sign you in. Try again.", "denied");
            return Redirect(flow.Origin + "/sso");
        }

        try
        {
            var who = await oidc.SignInAsync(code, flow.RedirectUri, flow.Verifier, flow.Nonce, ct);
            if (O.RequireMfa && !OidcClient.HadSecondFactor(who.Amr))
            {
                Fail(flow, $"{O.Name} signed you in with a password only. The journal needs two-step sign-in there: ask the server's owner to set this client's authorization policy to two_factor.", "no_mfa");
                return Redirect(flow.Origin + "/sso");
            }
            var link = await db.SsoLogins.FirstOrDefaultAsync(l => l.Issuer == who.Issuer && l.Subject == who.Subject, ct);
            if (flow.LinkUserId is { } linking)
            {
                if (link is not null && link.UserId != linking) Fail(flow, $"That {O.Name} account is already connected to another journal account.", "taken");
                else
                {
                    await SaveLinkAsync(linking, link, who, ct);
                }
            }
            else if (link is null) flow.Unlinked = who;
            else
            {
                flow.SignInUserId = link.UserId;
                link.LastUsedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }
        catch (OidcException ex) { Fail(flow, ex.Message, "failed"); }
        return Redirect(flow.Origin + "/sso");
    }

    private async Task SaveLinkAsync(string userId, SsoLogin? link, OidcIdentity who, CancellationToken ct)
    {
        var me = await db.Users.FirstAsync(u => u.Id == userId, ct);
        var name = who.Name is null ? null : encryption.Open(me.EncryptedDataKey).Encrypt(who.Name, Purpose.SsoName);
        if (link is not null) { link.NameEncrypted = name ?? link.NameEncrypted; await db.SaveChangesAsync(ct); return; }
        db.SsoLogins.Add(new SsoLogin { UserId = userId, Issuer = who.Issuer, Subject = who.Subject, NameEncrypted = name });
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(userId, "SSO_LINKED", O.Name);
    }

    private void Fail(Flow flow, string message, string code)
    {
        flow.Error = message;
        flow.ErrorCode = code;
        log.LogInformation("SSO sign-in didn't complete: {Code}", code);
    }

    /// <summary>Collects the result of the provider's sign-in (once): the session tokens, or that the account was linked.</summary>
    [HttpPost("finish")]
    public async Task<IActionResult> Finish()
    {
        var cookie = Request.Cookies[Cookie];
        Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/api/auth/sso" });
        if (string.IsNullOrEmpty(cookie) || !cache.TryGetValue(FlowKey(cookie), out Flow? flow) || flow is null || !flow.Called)
            return BadRequest(new { message = "This sign-in has expired. Start again.", code = "expired" });
        cache.Remove(FlowKey(cookie));
        var linking = flow.LinkUserId is not null;
        if (flow.Error is not null) return BadRequest(new { message = flow.Error, code = flow.ErrorCode, mode = linking ? "link" : "signin" });
        if (linking) return Ok(new { mode = "link" });
        if (flow.Unlinked is { } who)
        {
            var pending = OidcClient.NewSecret();
            cache.Set(PendingKey(pending), new Pending(who, DateTime.UtcNow), PendingLifetime);
            Response.Cookies.Append(PendingCookie, pending, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = flow.Origin.StartsWith("https://", StringComparison.Ordinal) || Request.IsHttps,
                Path = "/api/auth/sso", MaxAge = PendingLifetime, IsEssential = true,
            });
            return Ok(new { mode = "unlinked", provider = O.Name, account = who.Name });
        }

        var user = flow.SignInUserId is null ? null : await users.FindByIdAsync(flow.SignInUserId);
        if (user is null) return BadRequest(new { message = "This sign-in has expired. Start again.", code = "expired" });
        if (await users.IsLockedOutAsync(user)) return StatusCode(429, new { message = "Too many attempts. Try again in 15 minutes." });
        await users.ResetAccessFailedCountAsync(user);
        var tokens = await sessions.IssueAsync(HttpContext, user, flow.Remember, "sso");
        return Ok(new { mode = "signin", tokens });
    }

    /// <summary>
    /// Connects the provider account that signed in just now to the signed-in journal account, after the person said yes.
    /// Only on a journal sign-in (password or passkey, with its second step) made since: that's the identity check here.
    /// </summary>
    [HttpPost("pending/link")]
    [Authorize]
    public async Task<IActionResult> LinkPending(CancellationToken ct)
    {
        var cookie = Request.Cookies[PendingCookie];
        if (string.IsNullOrEmpty(cookie) || !cache.TryGetValue(PendingKey(cookie), out Pending? pending) || pending is null)
            return BadRequest(new { message = "This took too long, so nothing was connected. You can connect it any time under Settings → Security.", code = "expired" });
        if (!sessions.SignedInLocallySince(PrivateJournals.FamilyOf(User), pending.At))
            return StatusCode(403, new { message = "Connect it under Settings → Security, where you can confirm it's you.", code = "sign_in_first" });
        ForgetPending(cookie);
        var link = await db.SsoLogins.FirstOrDefaultAsync(l => l.Issuer == pending.Who.Issuer && l.Subject == pending.Who.Subject, ct);
        if (link is not null && link.UserId != UserId)
            return Conflict(new { message = $"That {O.Name} account is already connected to another journal account.", code = "taken" });
        await SaveLinkAsync(UserId, link, pending.Who, ct);
        return NoContent();
    }

    /// <summary>The person said no, or went back: forget the provider account.</summary>
    [HttpPost("pending/forget")]
    public IActionResult Forget()
    {
        ForgetPending(Request.Cookies[PendingCookie]);
        return NoContent();
    }

    private void ForgetPending(string? cookie)
    {
        if (!string.IsNullOrEmpty(cookie)) cache.Remove(PendingKey(cookie));
        Response.Cookies.Delete(PendingCookie, new CookieOptions { Path = "/api/auth/sso" });
    }

    /// <summary>Disconnects a provider account (needs a fresh identity check). Password sign-in is unaffected.</summary>
    [HttpPost("{id:int}/remove")]
    [Authorize]
    public async Task<IActionResult> Remove(int id, ReauthRequest request)
    {
        var link = await db.SsoLogins.FirstOrDefaultAsync(l => l.Id == id && l.UserId == UserId);
        if (link is null) return NotFound(new { message = "That connection doesn't exist." });
        if (!await sessions.ConsumeReauthAsync(UserId, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        db.SsoLogins.Remove(link);
        await db.SaveChangesAsync();
        await audit.LogAsync(UserId, "SSO_UNLINKED", O.Name);
        return NoContent();
    }
}
