using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Ai;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

public record SettingsDto(string UserName, string Role, string Theme, string FontSize, string PageWidth, int WeekStartsOn, string? TimeZoneId,
    bool AiEnabled, bool AiAutoSummary, bool AiAutoTags, bool AiSearch, bool AiServerConfigured, bool AiSemanticSearch, DateTime CreatedAt, bool MoodEnabled,
    bool AiBlurSuggest = true, List<string>? AiBlurTopics = null, int AppLockMinutes = 0, string? DefaultTemplate = null,
    int GoalDaysPerWeek = 0, int GoalWordsPerDay = 0, bool TranscribeConfigured = false);
public record UpdateSettingsRequest(string? Theme, string? FontSize, string? PageWidth, int? WeekStartsOn, string? TimeZoneId,
    bool? AiEnabled, bool? AiAutoSummary, bool? AiAutoTags, bool? AiSearch, bool? MoodEnabled = null,
    bool? AiBlurSuggest = null, List<string>? AiBlurTopics = null, string? DefaultTemplate = null,
    int? GoalDaysPerWeek = null, int? GoalWordsPerDay = null);
public record DeleteAccountRequest(string? ReauthToken, string? ConfirmUserName);

[ApiController]
[Authorize]
[Route("api")]
public class SettingsController(AppDbContext db, UserManager<ApplicationUser> users, AuthSessions sessions, IAiClient ai, ITranscriber transcriber, AuditService audit, AiImportJobs aiImports, AiAskJobs aiAsks) : ApiControllerBase
{
    private async Task<SettingsDto> DtoAsync(ApplicationUser u) => new(
        u.UserName!, await sessions.RoleOf(u), u.Theme, u.FontSize, u.PageWidth, u.WeekStartsOn, u.TimeZoneId,
        u.AiEnabled, u.AiAutoSummary, u.AiAutoTags, u.AiSearch, ai.IsConfigured, ai.EmbeddingsConfigured, u.CreatedAt, u.MoodEnabled,
        u.AiBlurSuggest, Blur.TopicNames.Where(t => ((BlurTopics)u.AiBlurTopics).HasFlag(t.Value)).Select(t => t.Key).ToList(),
        u.AppLockMinutes, u.DefaultTemplate, u.GoalDaysPerWeek, u.GoalWordsPerDay, transcriber.IsConfigured);

    [HttpGet("settings")]
    public async Task<IActionResult> Get() => Ok(await DtoAsync(await db.Users.FirstAsync(u => u.Id == UserId)));

    [HttpPut("settings")]
    public async Task<IActionResult> Update(UpdateSettingsRequest r)
    {
        var u = await db.Users.FirstAsync(x => x.Id == UserId);
        if (r.Theme is not null) { if (r.Theme is not ("system" or "light" or "dark")) return Problem400("Unknown theme."); u.Theme = r.Theme; }
        if (r.FontSize is not null) { if (r.FontSize is not ("small" or "medium" or "large" or "xlarge")) return Problem400("Unknown text size."); u.FontSize = r.FontSize; }
        if (r.PageWidth is not null) { if (r.PageWidth is not ("normal" or "wide" or "wider" or "full")) return Problem400("Unknown page width."); u.PageWidth = r.PageWidth; }
        if (r.WeekStartsOn is not null) u.WeekStartsOn = r.WeekStartsOn == 1 ? 1 : 0;
        if (r.TimeZoneId is not null) { if (!UserClock.IsValidTimeZone(r.TimeZoneId)) return Problem400("Unknown time zone."); u.TimeZoneId = r.TimeZoneId; }
        if (r.AiEnabled is not null && r.AiEnabled != u.AiEnabled)
        {
            u.AiEnabled = r.AiEnabled.Value;
            await audit.LogAsync(u.Id, u.AiEnabled ? "AI_ON" : "AI_OFF");
            if (!u.AiEnabled) { aiImports.RemoveAllFor(u.Id); aiAsks.RemoveAllFor(u.Id); }   // stop anything still being read
        }
        if (r.AiAutoSummary is not null) u.AiAutoSummary = r.AiAutoSummary.Value;
        if (r.AiAutoTags is not null) u.AiAutoTags = r.AiAutoTags.Value;
        if (r.AiSearch is not null) { u.AiSearch = r.AiSearch.Value; if (!u.AiSearch) aiAsks.RemoveAllFor(u.Id); }
        if (r.MoodEnabled is not null) u.MoodEnabled = r.MoodEnabled.Value;
        if (r.AiBlurSuggest is not null) u.AiBlurSuggest = r.AiBlurSuggest.Value;
        if (r.GoalDaysPerWeek is not null) { if (r.GoalDaysPerWeek is < 0 or > 7) return Problem400("Choose 0 to 7 days a week."); u.GoalDaysPerWeek = r.GoalDaysPerWeek.Value; }
        if (r.GoalWordsPerDay is not null) { if (r.GoalWordsPerDay is < 0 or > 10_000) return Problem400("Choose up to 10,000 words a day."); u.GoalWordsPerDay = r.GoalWordsPerDay.Value; }
        if (r.DefaultTemplate is not null)
        {
            // "" = none; a built-in's name; or one of this person's own templates.
            var t = r.DefaultTemplate.Trim();
            if (t.Length > 0 && !TemplatesController.BuiltIns.Contains(t)
                && !(Guid.TryParse(t, out var id) && await db.EntryTemplates.AnyAsync(x => x.Id == id && x.UserId == u.Id)))
                return Problem400("Unknown template.");
            u.DefaultTemplate = t.Length == 0 ? null : t;
        }
        if (r.AiBlurTopics is not null)
        {
            var topics = BlurTopics.None;
            foreach (var name in r.AiBlurTopics)
            {
                if (!Blur.TopicNames.TryGetValue(name, out var t)) return Problem400("Unknown topic.");
                topics |= t;
            }
            u.AiBlurTopics = (int)topics;
        }
        await db.SaveChangesAsync();
        return Ok(await DtoAsync(u));
    }

    [HttpGet("activity")]
    public async Task<IActionResult> Activity() =>
        Ok(await db.AuditEvents.AsNoTracking().Where(a => a.UserId == UserId).OrderByDescending(a => a.At).Take(100)
            .Select(a => new { a.Event, a.Detail, a.Ip, a.Device, a.At }).ToListAsync());

    /// <summary>Deletes the account and everything in it. Needs a fresh identity check and the username typed.</summary>
    [HttpPost("account/delete")]
    public async Task<IActionResult> DeleteAccount(DeleteAccountRequest r)
    {
        var u = await db.Users.FirstAsync(x => x.Id == UserId);
        if (!string.Equals(r.ConfirmUserName?.Trim(), u.UserName, StringComparison.Ordinal))
            return Problem400("Type your username exactly to confirm.");
        if (!await sessions.ConsumeReauthAsync(u.Id, r.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        aiImports.RemoveAllFor(u.Id);
        aiAsks.RemoveAllFor(u.Id);
        await db.AuditEvents.Where(a => a.UserId == u.Id).ExecuteDeleteAsync();
        var result = await users.DeleteAsync(u);   // entries, revisions, tags, passkeys and sessions cascade
        if (!result.Succeeded) return StatusCode(500, new { message = "The account couldn't be deleted." });
        Response.Cookies.Delete(AuthSessions.Cookie, new CookieOptions { Path = "/api/auth" });
        return NoContent();
    }
}
