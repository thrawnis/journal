using System.Globalization;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Formats;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

[ApiController]
[Authorize]
[Route("api/entries")]
public class EntriesController(AppDbContext db, EntryService entries, TagService tags, AuditService audit) : ApiControllerBase
{
    public static bool TryDate(string? s, out DateOnly date) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
        && date >= EntryService.MinDate && date <= EntryService.MaxDate;

    private IActionResult BadDate() => Problem400("Dates look like 2026-12-02.");

    /// <summary>The feed: days with something written (or tagged), newest first, a page at a time.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? before, [FromQuery] int limit = 20, [FromQuery] int? tagId = null)
    {
        limit = Math.Clamp(limit, 1, 100);
        var key = await entries.KeyAsync(UserId);
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Where(e => e.UserId == UserId && (e.ContentEncrypted != "" || e.Tags.Any()));
        if (before is not null)
        {
            if (!TryDate(before, out var b)) return BadDate();
            q = q.Where(e => e.EntryDate < b);
        }
        if (tagId is { } tid) q = q.Where(e => e.Tags.Any(t => t.TagId == tid));
        var page = await q.OrderByDescending(e => e.EntryDate).Take(limit + 1).ToListAsync();
        var names = await tags.NamesAsync(UserId, key);
        var items = page.Take(limit).Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)).ToList();
        return Ok(new { entries = items, hasMore = page.Count > limit, nextBefore = items.LastOrDefault()?.Date });
    }

    [HttpGet("{date}")]
    public async Task<IActionResult> Get(string date)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var e = await db.Entries.AsNoTracking().Include(x => x.Tags).Include(x => x.Ai).FirstOrDefaultAsync(x => x.UserId == UserId && x.EntryDate == d);
        if (e is null) return NotFound(new { message = "Nothing written for this day yet." });
        var key = await entries.KeyAsync(UserId);
        return Ok(entries.ToDto(key, e, e.Tags, await tags.NamesAsync(UserId, key), e.Ai));
    }

    /// <summary>Autosave. 409 with the current version when another device saved first.</summary>
    [HttpPut("{date}")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Save(string date, SaveEntryRequest request)
    {
        if (!TryDate(date, out var d)) return BadDate();
        SaveResult result;
        try { result = await entries.SaveAsync(UserId, d, request.Content, request.BaseVersion); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        var key = await entries.KeyAsync(UserId);
        var names = await tags.NamesAsync(UserId, key);
        async Task<EntryDto?> Dto(JournalEntry? e)
        {
            if (e is null) return null;
            var t = await db.EntryTags.AsNoTracking().Where(x => x.EntryId == e.Id).ToListAsync();
            return entries.ToDto(key, e, t, names, await entries.AiDataAsync(e.Id));
        }
        if (result.Status == SaveStatus.Conflict)
            return Conflict(new { message = "This day was changed on another device.", current = await Dto(result.Entry) });
        return Ok(new { status = result.Status.ToString().ToLowerInvariant(), entry = await Dto(result.Entry) });
    }

    [HttpDelete("{date}")]
    public async Task<IActionResult> Delete(string date)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var n = await db.Entries.Where(e => e.UserId == UserId && e.EntryDate == d).ExecuteDeleteAsync();
        if (n == 0) return NotFound();
        await tags.DeleteUnusedAsync(UserId);
        await audit.LogAsync(UserId, "ENTRY_DELETED");
        return NoContent();
    }

    [HttpPut("{date}/tags")]
    public async Task<IActionResult> SetTags(string date, SetTagsRequest request)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var e = await entries.SetTagsAsync(UserId, d, request.Names ?? []);
        var key = await entries.KeyAsync(UserId);
        var t = await db.EntryTags.AsNoTracking().Where(x => x.EntryId == e.Id).ToListAsync();
        return Ok(entries.ToDto(key, e, t, await tags.NamesAsync(UserId, key), await entries.AiDataAsync(e.Id)));
    }

    // ── Earlier versions ─────────────────────────────────────────────────────

    [HttpGet("{date}/revisions")]
    public async Task<IActionResult> Revisions(string date)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var key = await entries.KeyAsync(UserId);
        var list = await db.EntryRevisions.AsNoTracking()
            .Where(r => r.UserId == UserId && r.Entry.EntryDate == d)
            .OrderByDescending(r => r.SavedAt).ToListAsync();
        return Ok(list.Select(r =>
        {
            var plain = MarkdownText.ToPlainText(key.Decrypt(r.ContentEncrypted, Purpose.RevisionContent)).Replace('\n', ' ');
            return new { id = r.Id, savedAt = r.SavedAt, wordCount = r.WordCount, reason = r.Reason, preview = plain.Length > 160 ? plain[..157] + "…" : plain };
        }));
    }

    [HttpGet("{date}/revisions/{id:long}")]
    public async Task<IActionResult> Revision(string date, long id)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var r = await db.EntryRevisions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.UserId == UserId && x.Entry.EntryDate == d);
        if (r is null) return NotFound();
        var key = await entries.KeyAsync(UserId);
        return Ok(new { id = r.Id, savedAt = r.SavedAt, content = key.Decrypt(r.ContentEncrypted, Purpose.RevisionContent) });
    }

    [HttpPost("{date}/revisions/{id:long}/restore")]
    public async Task<IActionResult> Restore(string date, long id)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var r = await db.EntryRevisions.AsNoTracking().Include(x => x.Entry).FirstOrDefaultAsync(x => x.Id == id && x.UserId == UserId && x.Entry.EntryDate == d);
        if (r is null) return NotFound();
        var key = await entries.KeyAsync(UserId);
        var result = await entries.SaveAsync(UserId, d, key.Decrypt(r.ContentEncrypted, Purpose.RevisionContent), r.Entry.Version, "restore");
        if (result.Status == SaveStatus.Conflict) return Conflict(new { message = "This day changed meanwhile. Please try again." });
        var e = result.Entry!;
        var t = await db.EntryTags.AsNoTracking().Where(x => x.EntryId == e.Id).ToListAsync();
        return Ok(entries.ToDto(key, e, t, await tags.NamesAsync(UserId, key), await entries.AiDataAsync(e.Id)));
    }

    // ── Calendar, "on this day", stats ───────────────────────────────────────

    /// <summary>Every date with writing (for the calendar and "jump to").</summary>
    [HttpGet("dates")]
    public async Task<IActionResult> Dates()
    {
        var dates = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.ContentEncrypted != "")
            .OrderBy(e => e.EntryDate).Select(e => new { e.EntryDate, e.WordCount }).ToListAsync();
        return Ok(dates.Select(x => new { date = x.EntryDate.ToString("yyyy-MM-dd"), words = x.WordCount }));
    }

    [HttpGet("on-this-day")]
    public async Task<IActionResult> OnThisDay([FromQuery] string date)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var key = await entries.KeyAsync(UserId);
        var list = await db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai)
            .Where(e => e.UserId == UserId && e.ContentEncrypted != "" && e.EntryDate.Month == d.Month && e.EntryDate.Day == d.Day && e.EntryDate.Year < d.Year)
            .OrderByDescending(e => e.EntryDate).Take(20).ToListAsync();
        var names = await tags.NamesAsync(UserId, key);
        return Ok(list.Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)));
    }

    [HttpGet("stats")]
    public async Task<IActionResult> Stats([FromQuery] string? today)
    {
        var dates = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.ContentEncrypted != "")
            .Select(e => new { e.EntryDate, e.WordCount }).ToListAsync();
        var set = dates.Select(x => x.EntryDate).ToHashSet();
        var t = TryDate(today, out var td) ? td : DateOnly.FromDateTime(DateTime.UtcNow);
        var streak = 0;
        var day = set.Contains(t) ? t : t.AddDays(-1);   // today not written yet doesn't break the streak
        while (set.Contains(day)) { streak++; day = day.AddDays(-1); }
        return Ok(new
        {
            entries = dates.Count,
            words = dates.Sum(x => x.WordCount),
            streak,
            first = dates.Count == 0 ? null : dates.Min(x => x.EntryDate).ToString("yyyy-MM-dd"),
        });
    }
}
