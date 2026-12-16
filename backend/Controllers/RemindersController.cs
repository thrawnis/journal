using System.Net.Mail;
using System.Security.Cryptography;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

public record ReminderStatusDto(bool ServerConfigured, string? Email, bool EmailVerified, bool CodePending, bool Enabled, int Hour,
    string? TimeZoneId, DateTime? LastSentAt, string? LastError, bool Daily = true, int Minute = 0, bool SameDay = false);
/// <summary>
/// <c>Daily</c>: the daily reminder (journals' own reminders are set on each journal); <c>SameDay</c>: it's about today
/// (sent at the time if today has no entry yet) rather than about yesterday.
/// </summary>
public record UpdateRemindersRequest(bool? Enabled, int? Hour, bool? Daily = null, int? Minute = null, bool? SameDay = null);
public record ReminderEmailRequest(string? Email);
public record ReminderCodeRequest(string? Code);

/// <summary>Email reminders to write about yesterday or today (see <see cref="Reminders"/>).</summary>
[ApiController]
[Authorize]
[Route("api/reminders")]
public class RemindersController(AppDbContext db, EncryptionService encryption, Reminders reminders, IEmailSender email,
    AuditService audit, ILogger<RemindersController> log) : ApiControllerBase
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(30), CodeResendAfter = TimeSpan.FromSeconds(60);
    public const int MaxCodeAttempts = 5;

    private async Task<ApplicationUser> Me() => await db.Users.FirstAsync(u => u.Id == UserId);

    private ReminderStatusDto Dto(ApplicationUser u) => new(
        email.IsConfigured, reminders.EmailOf(u), u.ReminderEmailVerified,
        !u.ReminderEmailVerified && u.ReminderCodeHash is not null && u.ReminderCodeSentAt > DateTime.UtcNow - CodeLifetime,
        u.ReminderEnabled, u.ReminderHour, u.TimeZoneId, u.ReminderLastSentAt, u.ReminderEnabled ? u.ReminderError : null, u.ReminderDaily, u.ReminderMinute, u.ReminderSameDay);

    private static string CodeHash(string userId, string address, string code) =>
        Hashing.Sha256($"reminder-code\n{userId}\n{address.ToLowerInvariant()}\n{code}");

    public static string? NormalizeEmail(string? raw)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s) || s.Length > 254 || s.Any(char.IsWhiteSpace)) return null;
        if (!MailAddress.TryCreate(s, out var a) || a.Address != s || !a.Host.Contains('.')) return null;
        return s;
    }

    [HttpGet]
    public async Task<IActionResult> Get() => Ok(Dto(await Me()));

    [HttpPut]
    public async Task<IActionResult> Update(UpdateRemindersRequest r)
    {
        var u = await Me();
        if (r.Hour is int hour)
        {
            if (hour is < 0 or > 23) return Problem400("Choose an hour between 0 and 23.");
            u.ReminderHour = hour;
        }
        if (r.Minute is int minute)
        {
            if (minute is < 0 or > 59) return Problem400("Choose a minute between 0 and 59.");
            u.ReminderMinute = minute;
        }
        if (r.Daily is bool daily) u.ReminderDaily = daily;
        if (r.SameDay is bool sameDay) u.ReminderSameDay = sameDay;
        if (r.Enabled is bool on && on != u.ReminderEnabled)
        {
            if (on && !email.IsConfigured) return Problem400("Email isn't set up on this server.");
            if (on && !u.ReminderEmailVerified) return Problem400("Confirm your email address first.");
            u.ReminderEnabled = on;
            u.ReminderError = null;
            await audit.LogAsync(u.Id, on ? "REMINDERS_ON" : "REMINDERS_OFF");
        }
        await db.SaveChangesAsync();
        return Ok(Dto(u));
    }

    /// <summary>Sets the address for reminders and emails a code to confirm it. Sending again resends the code.</summary>
    [HttpPost("email")]
    [EnableRateLimiting("email")]
    public async Task<IActionResult> SetEmail(ReminderEmailRequest r, CancellationToken ct)
    {
        if (!email.IsConfigured) return Problem400("Email isn't set up on this server.");
        var address = NormalizeEmail(r.Email);
        if (address is null) return Problem400("Enter a valid email address.");
        var u = await Me();
        var current = reminders.EmailOf(u);
        var same = string.Equals(current, address, StringComparison.OrdinalIgnoreCase);
        if (same && u.ReminderEmailVerified) return Ok(Dto(u));
        if (same && u.ReminderCodeSentAt is DateTime last && DateTime.UtcNow - last < CodeResendAfter)
            return StatusCode(429, new { message = "A code was just sent. Wait a minute before asking for another." });

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        try { await email.SendAsync(reminders.CodeEmail(address, code), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Couldn't send a reminder confirmation code");
            return StatusCode(502, new { message = "The email couldn't be sent. Check the address, or ask the server's owner to check its email settings." });
        }
        if (!same)
        {
            u.ReminderEmailEncrypted = encryption.Open(u.EncryptedDataKey).Encrypt(address, Purpose.ReminderEmail);
            u.ReminderEmailVerified = false;
            u.ReminderEnabled = false;
            u.ReminderError = null;
        }
        u.ReminderCodeHash = CodeHash(u.Id, address, code);
        u.ReminderCodeSentAt = DateTime.UtcNow;
        u.ReminderCodeAttempts = 0;
        await db.SaveChangesAsync(ct);
        if (!same) await audit.LogAsync(u.Id, "REMINDER_EMAIL_SET");
        return Ok(Dto(u));
    }

    [HttpPost("email/verify")]
    [EnableRateLimiting("email")]
    public async Task<IActionResult> Verify(ReminderCodeRequest r)
    {
        var u = await Me();
        var address = reminders.EmailOf(u);
        if (address is null) return Problem400("Add an email address first.");
        if (u.ReminderEmailVerified) return Ok(Dto(u));
        if (u.ReminderCodeHash is null || u.ReminderCodeSentAt is not DateTime sent || DateTime.UtcNow - sent > CodeLifetime)
            return Problem400("That code has expired. Send a new one.");
        if (u.ReminderCodeAttempts >= MaxCodeAttempts) return Problem400("Too many wrong codes. Send a new one.");

        var code = new string((r.Code ?? "").Where(char.IsDigit).ToArray());
        var ok = code.Length == 6 && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(CodeHash(u.Id, address, code)), System.Text.Encoding.ASCII.GetBytes(u.ReminderCodeHash));
        if (!ok)
        {
            u.ReminderCodeAttempts++;
            await db.SaveChangesAsync();
            return Problem400(u.ReminderCodeAttempts >= MaxCodeAttempts ? "Too many wrong codes. Send a new one." : "That code isn't right.");
        }
        u.ReminderEmailVerified = true;
        u.ReminderCodeHash = null;
        u.ReminderCodeSentAt = null;
        u.ReminderCodeAttempts = 0;
        // Confirming an address is a clear sign of wanting reminders.
        u.ReminderEnabled = true;
        u.ReminderError = null;
        await db.SaveChangesAsync();
        await audit.LogAsync(u.Id, "REMINDER_EMAIL_VERIFIED");
        return Ok(Dto(u));
    }

    [HttpDelete("email")]
    public async Task<IActionResult> RemoveEmail()
    {
        var u = await Me();
        if (u.ReminderEmailEncrypted is null) return Ok(Dto(u));
        u.ReminderEmailEncrypted = null;
        u.ReminderEmailVerified = false;
        u.ReminderEnabled = false;
        u.ReminderCodeHash = null;
        u.ReminderCodeSentAt = null;
        u.ReminderCodeAttempts = 0;
        u.ReminderError = null;
        await db.SaveChangesAsync();
        await audit.LogAsync(u.Id, "REMINDER_EMAIL_REMOVED");
        return Ok(Dto(u));
    }

    [HttpPost("test")]
    [EnableRateLimiting("email")]
    public async Task<IActionResult> Test(CancellationToken ct)
    {
        if (!email.IsConfigured) return Problem400("Email isn't set up on this server.");
        var u = await Me();
        var address = reminders.EmailOf(u);
        if (address is null || !u.ReminderEmailVerified) return Problem400("Confirm your email address first.");
        try { await email.SendAsync(reminders.TestEmail(u, address), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Couldn't send a test reminder email");
            return StatusCode(502, new { message = "The email couldn't be sent. Ask the server's owner to check its email settings." });
        }
        return Ok(new { sentTo = address });
    }

    /// <summary>
    /// Turns reminders off from the link in a reminder email (no sign-in needed;
    /// the link is signed for this user and address). Mail apps' one-click
    /// "Unsubscribe" posts here too (RFC 8058).
    /// </summary>
    [HttpPost("unsubscribe")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Unsubscribe([FromQuery] string? u, [FromQuery] string? t)
    {
        var user = string.IsNullOrEmpty(u) ? null : await db.Users.FirstOrDefaultAsync(x => x.Id == u);
        var address = user is null ? null : reminders.EmailOf(user);
        if (user is null || address is null || !reminders.CheckUnsubscribeToken(user.Id, address, t))
            return BadRequest(new { message = "This link isn't valid any more. You can turn reminders off in Settings." });
        if (user.ReminderEnabled)
        {
            user.ReminderEnabled = false;
            await db.SaveChangesAsync();
            await audit.LogAsync(user.Id, "REMINDERS_UNSUBSCRIBED");
        }
        return Ok(new { message = "Reminder emails are off." });
    }
}
