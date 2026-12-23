using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Ai;
using Journal.Services.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>
/// The admin page, for the server owner (the Admin role): accounts, backups, email, AI, and registration, and the
/// admin commands (reset a second factor or password, unlock). Never anyone's journal content: counts and dates only.
/// Changes to an account need a fresh identity check.
/// </summary>
[ApiController]
[Authorize(Roles = Roles.Admin)]
[Route("api/admin")]
public class AdminController(AppDbContext db, UserManager<ApplicationUser> users, AuthSessions sessions, AuditService audit,
    BackupMonitor backups, IEmailSender email, IAiClient ai, ITranscriber transcriber, OidcClient oidc, ServerSettings server) : ApiControllerBase
{
    public record AdminUser(string Id, string UserName, string Role, DateTime CreatedAt, DateTime? LastActiveAt, int Passkeys, bool Totp,
        bool SecondFactor, bool Locked, bool Sso, int Entries, bool You);
    public record ReauthRequest(string? ReauthToken);
    public record RegistrationRequest(string? Mode, string? ReauthToken);

    /// <summary>Still an admin (the token's role could be up to 15 minutes old)?</summary>
    private async Task<ApplicationUser?> AdminAsync()
    {
        var me = await users.FindByIdAsync(UserId);
        return me is not null && await sessions.RoleOf(me) == Roles.Admin ? me : null;
    }

    [HttpGet]
    public async Task<IActionResult> Overview()
    {
        if (await AdminAsync() is null) return Forbid();
        var now = DateTime.UtcNow;
        var list = await db.Users.AsNoTracking().OrderBy(u => u.CreatedAt).ToListAsync();
        var active = await db.RefreshTokens.AsNoTracking().GroupBy(r => r.UserId).Select(g => new { g.Key, At = g.Max(r => r.ActiveAt) }).ToDictionaryAsync(x => x.Key, x => x.At);
        var passkeys = await db.PasskeyCredentials.AsNoTracking().GroupBy(c => c.UserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var entries = await db.Entries.IgnoreQueryFilters().AsNoTracking().Where(e => e.DeletedAt == null && e.ContentEncrypted != "")
            .GroupBy(e => e.UserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var sso = (await db.SsoLogins.AsNoTracking().Select(l => l.UserId).ToListAsync()).ToHashSet();
        var accounts = new List<AdminUser>();
        foreach (var u in list)
            accounts.Add(new AdminUser(u.Id, u.UserName!, await sessions.RoleOf(u), u.CreatedAt, active.TryGetValue(u.Id, out var a) ? a : null,
                passkeys.GetValueOrDefault(u.Id), u.TotpEnrolled, u.MfaEnrolled, u.LockoutEnd is { } end && end > now, sso.Contains(u.Id),
                entries.GetValueOrDefault(u.Id), u.Id == UserId));
        return Ok(new
        {
            accounts,
            backup = backups.Check(DateTimeOffset.UtcNow),
            backupAlerts = backups.AlertEmail is not null,
            email = email.IsConfigured,
            ai = new { configured = ai.IsConfigured, embeddings = ai.EmbeddingsConfigured, transcribe = transcriber.IsConfigured, users = list.Count(u => u.AiEnabled) },
            sso = oidc.Options.IsConfigured,
            registration = await server.RegistrationModeAsync(),
        });
    }

    [HttpPost("users/{id}/reset-mfa")]
    public async Task<IActionResult> ResetMfa(string id, ReauthRequest r)
    {
        var (me, target, refusal) = await TargetAsync(id, r.ReauthToken, notYourself: "Reset your own sign-in steps in Settings → Security.");
        if (refusal is not null) return refusal;
        await db.PasskeyCredentials.Where(c => c.UserId == target!.Id).ExecuteDeleteAsync();
        await users.ResetAuthenticatorKeyAsync(target!);
        await users.SetAuthenticationTokenAsync(target!, "[AspNetUserStore]", "RecoveryCodes", null);
        target!.MfaEnrolled = false; target.TotpEnrolled = false;
        await users.UpdateAsync(target);
        await users.UpdateSecurityStampAsync(target);   // signs them out everywhere
        await sessions.RevokeAllAsync(target.Id);
        await audit.LogAsync(target.Id, "ADMIN_RESET_MFA", $"by {me!.UserName}");
        await audit.LogAsync(me.Id, "ADMIN_ACTION", $"reset two-step sign-in for {target.UserName}");
        return NoContent();
    }

    [HttpPost("users/{id}/reset-password")]
    public async Task<IActionResult> ResetPassword(string id, ReauthRequest r)
    {
        var (me, target, refusal) = await TargetAsync(id, r.ReauthToken, notYourself: "Change your own password in Settings → Security.");
        if (refusal is not null) return refusal;
        var temp = Hashing.NewToken(12);
        var result = await users.ResetPasswordAsync(target!, await users.GeneratePasswordResetTokenAsync(target!), temp);
        if (!result.Succeeded) return Problem400(string.Join(" ", result.Errors.Select(e => e.Description)));
        await sessions.RevokeAllAsync(target!.Id);
        await audit.LogAsync(target.Id, "ADMIN_RESET_PASSWORD", $"by {me!.UserName}");
        await audit.LogAsync(me.Id, "ADMIN_ACTION", $"reset the password of {target.UserName}");
        return Ok(new { temporaryPassword = temp });
    }

    [HttpPost("users/{id}/unlock")]
    public async Task<IActionResult> Unlock(string id, ReauthRequest r)
    {
        var (me, target, refusal) = await TargetAsync(id, r.ReauthToken, notYourself: null);
        if (refusal is not null) return refusal;
        await users.SetLockoutEndDateAsync(target!, null);
        await users.ResetAccessFailedCountAsync(target!);
        await audit.LogAsync(target!.Id, "ADMIN_UNLOCK", $"by {me!.UserName}");
        return NoContent();
    }

    [HttpPut("registration")]
    public async Task<IActionResult> Registration(RegistrationRequest r)
    {
        var me = await AdminAsync();
        if (me is null) return Forbid();
        var mode = r.Mode?.Trim().ToLowerInvariant() ?? "";
        if (!ServerSettings.RegistrationModes.Contains(mode)) return Problem400("Choose first-only, open or closed.");
        if (!await sessions.ConsumeReauthAsync(me.Id, r.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        await server.SetAsync(ServerSettings.RegistrationKey, mode);
        await audit.LogAsync(me.Id, "ADMIN_ACTION", $"registration: {mode}");
        return Ok(new { registration = mode });
    }

    /// <summary>Sends a test email to the backup-alert address, else to the admin's own confirmed reminder address.</summary>
    [HttpPost("test-email")]
    public async Task<IActionResult> TestEmail([FromServices] Reminders reminders)
    {
        var me = await AdminAsync();
        if (me is null) return Forbid();
        if (!email.IsConfigured) return Problem400("Email isn't set up on the server (SMTP_HOST, SMTP_FROM).");
        var to = backups.AlertEmail ?? (me.ReminderEmailVerified ? reminders.EmailOf(me) : null);
        if (to is null) return Problem400("Set BACKUP_ALERT_EMAIL, or confirm your own address in Settings → Reminders, to send a test.");
        try
        {
            await email.SendAsync(new EmailMessage(to, $"{reminders.AppName}: test email", "This is a test from the admin page. Email works.",
                "<p>This is a test from the admin page. Email works.</p>"));
        }
        catch (Exception ex) { return StatusCode(502, new { message = $"The email couldn't be sent: {ex.Message}" }); }
        return Ok(new { sentTo = to });
    }

    /// <summary>Asks the AI server for a one-word reply (no one's writing is sent).</summary>
    [HttpPost("test-ai")]
    public async Task<IActionResult> TestAi(CancellationToken ct)
    {
        if (await AdminAsync() is null) return Forbid();
        if (!ai.IsConfigured) return Problem400("AI isn't set up on the server (AI_BASE_URL, AI_MODEL).");
        try
        {
            var reply = await ai.ChatAsync([new ChatMessage("system", "Reply with the single word OK."), new ChatMessage("user", "Are you there?")], json: false, ct);
            return Ok(new { reply = reply.Length > 80 ? reply[..80] : reply });
        }
        catch (AiUnavailableException ex) { return StatusCode(502, new { message = ex.Message }); }
    }

    private async Task<(ApplicationUser? me, ApplicationUser? target, IActionResult? refusal)> TargetAsync(string id, string? reauth, string? notYourself)
    {
        var me = await AdminAsync();
        if (me is null) return (null, null, Forbid());
        if (notYourself is not null && id == me.Id) return (null, null, Problem400(notYourself));
        var target = await users.FindByIdAsync(id);
        if (target is null) return (null, null, NotFound());
        if (!await sessions.ConsumeReauthAsync(me.Id, reauth)) return (null, null, Unauthorized(new { message = "Please confirm it's you first." }));
        return (me, target, null);
    }
}
