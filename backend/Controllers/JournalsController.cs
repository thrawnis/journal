using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

public record JournalPrivateRequest(bool Private);
public record JournalReminderRequest(int? Days);
public record DefaultJournalRequest(int? Id);
public record ShowPrivateRequest(string? ReauthToken);

/// <summary>
/// Each journal's settings: the default journal (new entries go in it), private journals (hidden until the
/// person confirms it's them), and reminders after some days without writing in a journal.
/// </summary>
[ApiController]
[Authorize]
[Route("api/journals")]
public class JournalsController(AppDbContext db, PrivateJournals privateJournals, AuthSessions sessions, AuditService audit) : ApiControllerBase
{
    public const int MaxReminderDays = 365;

    private Task<Tag?> JournalAsync(int id) =>
        db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == UserId && t.Kind == TagKind.Journal);

    /// <summary>Whether the person has private journals, and until when they're shown on this sign-in (null: hidden).</summary>
    [HttpGet("private")]
    public async Task<IActionResult> PrivateStatus()
    {
        var count = (await privateJournals.PrivateIdsAsync(UserId)).Length;
        var until = count == 0 ? null : await privateJournals.ShownUntilAsync(UserId, PrivateJournals.FamilyOf(User));
        return Ok(new { count, shownUntil = until });
    }

    /// <summary>Shows private journals on this sign-in, once the person has confirmed it's them.</summary>
    [HttpPost("private/show")]
    public async Task<IActionResult> ShowPrivate(ShowPrivateRequest request)
    {
        var family = PrivateJournals.FamilyOf(User);
        if (string.IsNullOrEmpty(family)) return Problem400("Sign out and in again to show private journals.");
        if (!await sessions.ConsumeReauthAsync(UserId, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        var until = await privateJournals.ShowAsync(UserId, family);
        await audit.LogAsync(UserId, "PRIVATE_JOURNALS_SHOWN");
        return Ok(new { shownUntil = until });
    }

    /// <summary>Hides private journals again on this sign-in.</summary>
    [HttpPost("private/hide")]
    public async Task<IActionResult> HidePrivate()
    {
        await privateJournals.HideAsync(UserId, PrivateJournals.FamilyOf(User) ?? "");
        return NoContent();
    }

    /// <summary>Makes a journal private, or not. Making one not private needs it shown (or its entries would appear without a check).</summary>
    [HttpPut("{id:int}/private")]
    public async Task<IActionResult> SetPrivate(int id, JournalPrivateRequest request)
    {
        var tag = await JournalAsync(id);
        if (tag is null) return NotFound();
        if (!request.Private && db.HiddenJournalIds.Contains(id)) return StatusCode(403, new { message = "Show your private journals first." });
        if (request.Private && await db.Users.AnyAsync(u => u.Id == UserId && u.DefaultJournalId == id))
            return Problem400("Your default journal can't be private. Choose another default first.");
        if (tag.Private == request.Private) return Ok(new { id, @private = tag.Private });
        tag.Private = request.Private;
        await db.SaveChangesAsync();
        await audit.LogAsync(UserId, request.Private ? "JOURNAL_MADE_PRIVATE" : "JOURNAL_MADE_PUBLIC");
        return Ok(new { id, @private = tag.Private });
    }

    /// <summary>Emails a reminder after this many days without writing in the journal (null turns it off).</summary>
    [HttpPut("{id:int}/reminder")]
    public async Task<IActionResult> SetReminder(int id, JournalReminderRequest request)
    {
        if (request.Days is { } d && (d < 1 || d > MaxReminderDays)) return Problem400($"Choose between 1 and {MaxReminderDays} days.");
        var tag = await JournalAsync(id);
        if (tag is null) return NotFound();
        if (tag.ReminderDays != request.Days)
        {
            var tz = await db.Users.Where(u => u.Id == UserId).Select(u => u.TimeZoneId).FirstAsync();
            tag.ReminderDays = request.Days;
            // Counted from today: days before the reminder was set don't count.
            tag.ReminderSince = request.Days is null ? null : DateOnly.FromDateTime(Reminders.LocalNow(DateTime.UtcNow, tz));
            tag.ReminderSentOn = null;
            await db.SaveChangesAsync();
        }
        return Ok(new { id, reminderDays = tag.ReminderDays });
    }

    /// <summary>The journal new entries go in (null: none).</summary>
    [HttpPut("default")]
    public async Task<IActionResult> SetDefault(DefaultJournalRequest request)
    {
        if (request.Id is { } id)
        {
            var tag = await JournalAsync(id);
            if (tag is null) return NotFound();
            if (tag.Private) return Problem400("A private journal can't be the default.");
        }
        var user = await db.Users.FirstAsync(u => u.Id == UserId);
        user.DefaultJournalId = request.Id;
        await db.SaveChangesAsync();
        return Ok(new { id = request.Id });
    }
}
