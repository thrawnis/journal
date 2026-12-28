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
public class EntriesController(AppDbContext db, EntryService entries, TagService tags, AuditService audit, AuthSessions sessions, DayCombiner days) : ApiControllerBase
{
    public static bool TryDate(string? s, out DateOnly date) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
        && date >= EntryService.MinDate && date <= EntryService.MaxDate;

    private IActionResult BadDate() => Problem400("Dates look like 2026-12-02.");
    private IActionResult BadRef() => Problem400("Name an entry by its date (like 2026-12-02) or its id.");
    private IActionResult BadPeriod() => Problem400("Choose a day (like 2019-06-10), a range of days (like 2019-06-10/2019-06-14), a month (like 2019-06) or a year (like 2019).");

    private async Task<EntryDto> DtoAsync(UserKey key, JournalEntry e, Dictionary<int, string>? names = null)
    {
        var t = await db.EntryTags.AsNoTracking().Where(x => x.EntryId == e.Id).ToListAsync();
        await PhotoService.LoadAsync(db, e);
        return entries.ToDto(key, e, t, names ?? await tags.NamesAsync(UserId, key), await entries.AiDataAsync(e.Id));
    }

    /// <summary>"date~precision~id": where the feed's last page ended.</summary>
    private static string Cursor(JournalEntry e) => $"{e.EntryDate:yyyy-MM-dd}~{(int)e.Precision}~{e.Id}";

    /// <summary>
    /// The feed: entries newest first, a page at a time. Day entries with something
    /// written (or tagged), and range, month and year entries, which sit at their
    /// first day (below that day's own entries: ranges, then the month, then the year).
    /// <paramref name="before"/> pages towards older entries: a date (everything before it) or the previous page's <c>nextBefore</c>.
    /// <paramref name="after"/> pages towards newer ones, for a feed opened at a date: a date (everything after it) or the
    /// previous page's <c>nextAfter</c>; the page holds the entries just newer than that, still newest first.
    /// Filters (all optional, combined): <paramref name="tagId"/> / <paramref name="tagList"/> (comma-separated ids; entries
    /// with every one), <paramref name="starred"/>, <paramref name="kind"/> ("days" or "periods" for month and year
    /// entries) and <paramref name="noSummary"/> (written entries without a current AI summary).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? before, [FromQuery] string? after, [FromQuery] int limit = 20, [FromQuery] int? tagId = null,
        [FromQuery(Name = "tags")] string? tagList = null, [FromQuery] bool starred = false, [FromQuery] string? kind = null, [FromQuery] bool noSummary = false)
    {
        limit = Math.Clamp(limit, 1, 100);
        if (before is not null && after is not null) return Problem400("Page one way at a time.");
        if (kind is not (null or "" or "all" or "days" or "periods")) return Problem400("kind is days or periods.");
        var key = await entries.KeyAsync(UserId);
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Include(e => e.Photos).Include(e => e.VoiceNotes)
            .Where(e => e.UserId == UserId && (e.ContentEncrypted != "" || e.Tags.Any() || e.Starred || e.Photos.Any() || e.VoiceNotes.Any() || e.Precision != DatePrecision.Day));
        var tagIds = (tagList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var i) ? i : -1).Where(i => i > 0).ToList();
        if (tagId is { } tid) tagIds.Add(tid);
        foreach (var id in tagIds.Distinct()) q = q.Where(e => e.Tags.Any(t => t.TagId == id));
        if (starred) q = q.Where(e => e.Starred);
        if (kind == "days") q = q.Where(e => e.Precision == DatePrecision.Day);
        if (kind == "periods") q = q.Where(e => e.Precision != DatePrecision.Day);
        if (noSummary) q = q.Where(e => e.ContentEncrypted != "" && (e.Ai == null || e.Ai.SummaryEncrypted == null || e.Ai.ProcessedHash != e.ContentHash));
        var names = await tags.NamesAsync(UserId, key);

        if (after is not null)
        {
            // Closest first, so the page is the run of entries just above where the feed starts.
            var page = new List<JournalEntry>();
            if (!TryCursor(after, out var a, out var p, out var lastId)) return BadCursor(after);
            if (p is { } ap)
            {
                var tie = await q.Where(e => e.EntryDate == a && e.Precision == ap)
                    .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).ToListAsync();
                var at = tie.FindIndex(e => e.Id == lastId);
                if (at > 0) page.AddRange(tie.Take(at).Reverse());
                var rank = Period.Rank(ap);
                q = q.Where(e => e.EntryDate > a || (e.EntryDate == a
                    && (e.Precision == DatePrecision.Day ? 0 : e.Precision == DatePrecision.Range ? 1 : e.Precision == DatePrecision.Month ? 2 : 3) < rank));
            }
            else q = q.Where(e => e.EntryDate > a);
            if (page.Count <= limit)
                page.AddRange(await q.OrderBy(e => e.EntryDate).ThenByDescending(Period.RankOf).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id)
                    .Take(limit + 1 - page.Count).ToListAsync());
            var shownNewer = page.Take(limit).Reverse().ToList();
            return Ok(new
            {
                entries = shownNewer.Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)).ToList(),
                hasMore = page.Count > limit,
                nextAfter = shownNewer.Count > 0 ? Cursor(shownNewer[0]) : null,
            });
        }

        var older = new List<JournalEntry>();
        if (before is not null)
        {
            if (!TryCursor(before, out var b, out var p, out var lastId)) return BadCursor(before);
            if (p is { } bp)
            {
                // The rest of the period the last page ended in, then everything older.
                var tie = await q.Where(e => e.EntryDate == b && e.Precision == bp)
                    .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).ToListAsync();
                var at = tie.FindIndex(e => e.Id == lastId);
                older.AddRange(tie.Skip(at + 1));
                var rank = Period.Rank(bp);
                q = q.Where(e => e.EntryDate < b || (e.EntryDate == b
                    && (e.Precision == DatePrecision.Day ? 0 : e.Precision == DatePrecision.Range ? 1 : e.Precision == DatePrecision.Month ? 2 : 3) > rank));
            }
            else q = q.Where(e => e.EntryDate < b);
        }
        if (older.Count <= limit)
            older.AddRange(await q.OrderByDescending(e => e.EntryDate).ThenBy(Period.RankOf).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
                .Take(limit + 1 - older.Count).ToListAsync());
        var shown = older.Take(limit).ToList();
        var items = shown.Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)).ToList();
        return Ok(new { entries = items, hasMore = older.Count > limit, nextBefore = shown.Count > 0 ? Cursor(shown[^1]) : null });
    }

    /// <summary>A plain date, or a "date~precision~id" cursor.</summary>
    private static bool TryCursor(string s, out DateOnly date, out DatePrecision? precision, out Guid id)
    {
        precision = null; id = Guid.Empty;
        var parts = s.Split('~');
        if (!TryDate(parts[0], out date)) return false;
        if (parts.Length == 1) return true;
        if (parts.Length == 3 && int.TryParse(parts[1], out var pi) && Enum.IsDefined((DatePrecision)pi) && Guid.TryParse(parts[2], out id))
        {
            precision = (DatePrecision)pi;
            return true;
        }
        return false;
    }

    private IActionResult BadCursor(string s) => TryDate(s.Split('~')[0], out _) ? Problem400("That page link isn't valid.") : BadDate();

    /// <summary>Every range, month and year entry, newest first (optionally those starting in one year).</summary>
    [HttpGet("periods")]
    public async Task<IActionResult> Periods([FromQuery] int? year)
    {
        var key = await entries.KeyAsync(UserId);
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Include(e => e.Photos).Include(e => e.VoiceNotes).Where(e => e.UserId == UserId && e.Precision != DatePrecision.Day);
        if (year is { } y) q = q.Where(e => e.EntryDate.Year == y);
        var list = await q.OrderByDescending(e => e.EntryDate).ThenBy(Period.RankOf).ThenByDescending(e => e.CreatedAt).Take(5000).ToListAsync();
        var names = await tags.NamesAsync(UserId, key);
        return Ok(list.Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)));
    }

    /// <summary>409 <c>day_taken</c>: the day has its entry already (<c>entry</c>), so there won't be a second one.</summary>
    private async Task<IActionResult> DayTakenAsync(JournalEntry there) => Conflict(new
    {
        code = "day_taken", message = $"{Period.Of(there).Label} already has an entry.",
        entry = await DtoAsync(await entries.KeyAsync(UserId), there),
    });

    /// <summary>A new entry: a day's, when it has none yet, or one for a range of days, a month or a year. Optionally in a journal.</summary>
    [HttpPost]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Create(CreateEntryRequest request)
    {
        if (!Period.TryParse(request.Period, out var p)) return BadPeriod();
        if (request.Journal is { } j && (db.HiddenJournalIds.Contains(j) || !await db.Tags.AnyAsync(t => t.Id == j && t.UserId == UserId && t.Kind == TagKind.Journal)))
            return Problem400("That journal doesn't exist.");
        if (p.IsDay && await days.TakenByAsync(UserId, p.Start, request.Journal is { } id ? [id] : []) is { } there) return await DayTakenAsync(there);
        JournalEntry e;
        try { e = await entries.CreateAsync(UserId, p, request.Title, request.Content, journal: request.Journal); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        await audit.LogAsync(UserId, "ENTRY_CREATED", p.Precision.ToString().ToLowerInvariant());
        var key = await entries.KeyAsync(UserId);
        return StatusCode(201, await DtoAsync(key, e));
    }

    /// <summary>A range, month or year entry by its title (for <c>[[Title]]</c> links): the newest with that title.</summary>
    [HttpGet("by-title")]
    public async Task<IActionResult> ByTitle([FromQuery] string? title)
    {
        var wanted = EntryLinks.TitleKey(title);
        if (wanted.Length == 0) return Problem400("Give a title.");
        var key = await entries.KeyAsync(UserId);
        var list = await db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Include(e => e.Photos).Include(e => e.VoiceNotes)
            .Where(e => e.UserId == UserId && e.Precision != DatePrecision.Day && e.TitleEncrypted != "")
            .OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.CreatedAt).ToListAsync();
        var e = list.FirstOrDefault(x => EntryLinks.TitleKey(EntryService.DecryptTitle(key, x)) == wanted);
        if (e is null) return NotFound(new { message = "No entry has that title." });
        return Ok(entries.ToDto(key, e, e.Tags, await tags.NamesAsync(UserId, key), e.Ai));
    }

    /// <summary>
    /// The entries that link to this one ("Mentioned in"): by its date, its month or year, or its title.
    /// Content is encrypted, so the user's entries are decrypted and read in memory, like search.
    /// </summary>
    [HttpGet("{key}/backlinks")]
    public async Task<IActionResult> Backlinks(string key)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var k = await entries.KeyAsync(UserId);
        var target = await r.In(db.Entries.AsNoTracking(), UserId).FirstOrDefaultAsync();
        var self = target ?? (r.Date is { } d ? new JournalEntry { EntryDate = d, Precision = DatePrecision.Day } : null);
        if (self is null) return NotFound();
        var title = self.Precision == DatePrecision.Day || target is null ? null : EntryService.DecryptTitle(k, self);
        var all = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.ContentEncrypted != "")
            .OrderByDescending(e => e.EntryDate).ThenBy(Period.RankOf).ThenByDescending(e => e.CreatedAt).ToListAsync();
        var found = new List<object>();
        foreach (var e in all)
        {
            if (target is not null && e.Id == target.Id) continue;
            if (self.Precision == DatePrecision.Day && e.Precision == DatePrecision.Day && e.EntryDate == self.EntryDate) continue;   // the day's own entries
            var text = entries.Decrypt(k, e);
            if (!text.Contains("[[", StringComparison.Ordinal)) continue;
            var link = EntryLinks.In(text).FirstOrDefault(l => EntryLinks.Names(l.Target, self, title));
            if (link is null) continue;
            found.Add(new
            {
                id = e.Id, date = e.EntryDate.ToString("yyyy-MM-dd"), precision = e.Precision.ToString().ToLowerInvariant(), period = Period.Of(e).Key,
                title = e.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(k, e),
                snippet = EntryLinks.Snippet(text, link),
                blurred = Blur.Shows(e, text),
            });
            if (found.Count >= 200) break;
        }
        return Ok(found);
    }

    [HttpGet("{key}")]
    public async Task<IActionResult> Get(string key)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var e = await r.In(db.Entries.AsNoTracking().Include(x => x.Tags).Include(x => x.Ai).Include(x => x.Photos).Include(x => x.VoiceNotes), UserId).FirstOrDefaultAsync();
        if (e is null) return NotFound(new { message = r.Date is null ? "That entry doesn't exist (it may have been deleted)." : "Nothing written for this day yet." });
        var k = await entries.KeyAsync(UserId);
        return Ok(entries.ToDto(k, e, e.Tags, await tags.NamesAsync(UserId, k), e.Ai));
    }

    /// <summary>Autosave. 409 with the current version when another device saved first (current is null if it was deleted).</summary>
    [HttpPut("{key}")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Save(string key, SaveEntryRequest request)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        SaveResult result;
        try { result = await entries.SaveAsync(UserId, r, request.Content, request.BaseVersion); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        var k = await entries.KeyAsync(UserId);
        var names = await tags.NamesAsync(UserId, k);
        async Task<EntryDto?> Dto(JournalEntry? e) => e is null ? null : await DtoAsync(k, e, names);
        if (result.Status == SaveStatus.Conflict)
            return Conflict(new { message = r.Date is null ? "This entry was changed on another device." : "This day was changed on another device.", current = await Dto(result.Entry) });
        return Ok(new { status = result.Status.ToString().ToLowerInvariant(), entry = await Dto(result.Entry) });
    }

    /// <summary>
    /// Moves an entry to another day, range, month or year, and sets its title (days have none). A day that has an entry
    /// answers 409 <c>day_taken</c>; with <c>combine</c>, the entry becomes part of that one, which is returned.
    /// </summary>
    [HttpPut("{id:guid}/period")]
    public async Task<IActionResult> SetPeriod(Guid id, SetPeriodRequest request)
    {
        if (!Period.TryParse(request.Period, out var p)) return BadPeriod();
        JournalEntry? e;
        try
        {
            if (p.IsDay && !await db.Entries.AnyAsync(x => x.Id == id && x.UserId == UserId)) return NotFound();
            // (One of a day's separate entries, from before a day had one, can stay on its day.)
            if (p.IsDay && !await db.Entries.AnyAsync(x => x.Id == id && x.Precision == DatePrecision.Day && x.EntryDate == p.Start)
                && await days.TakenByAsync(UserId, p.Start, await days.JournalsOfAsync(id), except: id) is { } there)
            {
                if (!request.Combine) return await DayTakenAsync(there);
                e = await days.FoldAsync(UserId, id, there.Id, "move");
            }
            else e = await entries.SetPeriodAsync(UserId, id, p, request.Title);
        }
        catch (InvalidOperationException) { return Conflict(new { message = "That day changed while it was being combined. Try again." }); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        if (e is null) return NotFound();
        return Ok(await DtoAsync(await entries.KeyAsync(UserId), e));
    }

    [HttpDelete("{key}")]
    public async Task<IActionResult> Delete(string key)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        // To the Trash, where it can be restored for a while (see TrashController).
        var now = DateTime.UtcNow;
        // One entry: a date names the day's first (its other entries stay).
        var id = await r.In(db.Entries, UserId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync();
        if (id is null) return NotFound();
        await db.Entries.Where(e => e.Id == id && e.UserId == UserId).ExecuteUpdateAsync(s => s.SetProperty(e => e.DeletedAt, now));
        await audit.LogAsync(UserId, "ENTRY_TRASHED");
        return NoContent();
    }

    [HttpPut("{key}/star")]
    public async Task<IActionResult> Star(string key, StarRequest request)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var e = await entries.SetStarredAsync(UserId, r, request.Starred);
        if (e is null) return NotFound();
        return Ok(await DtoAsync(await entries.KeyAsync(UserId), e));
    }

    /// <summary>Blurs a whole entry on screen (or stops). Not an edit of its text, so its version doesn't change.</summary>
    [HttpPut("{key}/blur")]
    public async Task<IActionResult> SetBlurred(string key, BlurRequest request)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var e = await entries.SetBlurredAsync(UserId, r, request.Blurred);
        if (e is null) return NotFound();
        return Ok(await DtoAsync(await entries.KeyAsync(UserId), e));
    }

    /// <summary>Puts the AI's suggestion of what to blur aside; those passages aren't suggested again.</summary>
    [HttpPost("{id:guid}/blur-suggestion/dismiss")]
    public async Task<IActionResult> DismissBlurSuggestion(Guid id) =>
        await entries.DismissBlurSuggestionAsync(UserId, id) ? NoContent() : NotFound();

    /// <summary>
    /// Blurred text is shown once the person confirms it's them. The text is already theirs to read, so nothing
    /// is unlocked here: this only checks the confirmation, and the app shows blurred text for a while.
    /// </summary>
    [HttpPost("blurred/show")]
    public async Task<IActionResult> ShowBlurred(ShowBlurredRequest request)
    {
        if (!await sessions.ConsumeReauthAsync(UserId, request.ReauthToken)) return Unauthorized(new { message = "Please confirm it's you first." });
        return Ok(new { minutes = Blur.ShowMinutes });
    }

    /// <summary>Rates a day 1–5 (or clears it with null). The rating belongs to the day, whatever entries it has.</summary>
    [HttpPut("{date}/mood")]
    public async Task<IActionResult> Mood(string date, MoodRequest request)
    {
        if (!TryDate(date, out var d)) return BadDate();
        if (request.Mood is { } m && (m < EntryService.MinMood || m > EntryService.MaxMood)) return Problem400("Ratings go from 1 to 5.");
        await entries.SetMoodAsync(UserId, d, request.Mood);
        return Ok(new { date = d.ToString("yyyy-MM-dd"), mood = request.Mood });
    }

    /// <summary>Every rated day and its rating (for the calendars). Ratings are decrypted here; nothing else is.</summary>
    [HttpGet("moods")]
    public async Task<IActionResult> Moods()
    {
        var moods = await entries.MoodsAsync(UserId);
        return Ok(moods.OrderBy(x => x.Key).Select(x => new { date = x.Key.ToString("yyyy-MM-dd"), mood = x.Value }));
    }

    [HttpPut("{key}/tags")]
    public async Task<IActionResult> SetTags(string key, SetTagsRequest request)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var e = await entries.SetTagsAsync(UserId, r, request.Names ?? []);
        if (e is null) return NotFound();
        return Ok(await DtoAsync(await entries.KeyAsync(UserId), e));
    }

    // ── Earlier versions ─────────────────────────────────────────────────────

    private async Task<Guid?> EntryIdAsync(EntryRef r) => await r.In(db.Entries, UserId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync();

    [HttpGet("{key}/revisions")]
    public async Task<IActionResult> Revisions(string key)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var id = await EntryIdAsync(r);
        if (id is null) return Ok(Array.Empty<object>());
        var k = await entries.KeyAsync(UserId);
        var list = await db.EntryRevisions.AsNoTracking()
            .Where(x => x.UserId == UserId && x.EntryId == id)
            .OrderByDescending(x => x.SavedAt).ToListAsync();
        return Ok(list.Select(x =>
        {
            var md = k.Decrypt(x.ContentEncrypted, Purpose.RevisionContent);
            var plain = Blur.StripMarks(MarkdownText.ToPlainText(md)).Replace('\n', ' ');
            return new { id = x.Id, savedAt = x.SavedAt, wordCount = x.WordCount, reason = x.Reason, preview = plain.Length > 160 ? plain[..157] + "…" : plain, blurred = Blur.HasMarks(md) };
        }));
    }

    [HttpGet("{key}/revisions/{id:long}")]
    public async Task<IActionResult> Revision(string key, long id)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var entryId = await EntryIdAsync(r);
        var x = await db.EntryRevisions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.UserId == UserId && v.EntryId == entryId);
        if (x is null) return NotFound();
        var k = await entries.KeyAsync(UserId);
        return Ok(new { id = x.Id, savedAt = x.SavedAt, content = k.Decrypt(x.ContentEncrypted, Purpose.RevisionContent) });
    }

    [HttpPost("{key}/revisions/{id:long}/restore")]
    public async Task<IActionResult> Restore(string key, long id)
    {
        if (!EntryRef.TryParse(key, out var r)) return BadRef();
        var entryId = await EntryIdAsync(r);
        var x = await db.EntryRevisions.AsNoTracking().Include(v => v.Entry).FirstOrDefaultAsync(v => v.Id == id && v.UserId == UserId && v.EntryId == entryId);
        if (x is null) return NotFound();
        var k = await entries.KeyAsync(UserId);
        var result = await entries.SaveAsync(UserId, r, k.Decrypt(x.ContentEncrypted, Purpose.RevisionContent), x.Entry.Version, "restore");
        if (result.Status == SaveStatus.Conflict) return Conflict(new { message = "This entry changed meanwhile. Please try again." });
        return Ok(await DtoAsync(k, result.Entry!));
    }

    // ── Calendar, "on this day", stats ───────────────────────────────────────

    /// <summary>Every date with writing (for the calendar and "jump to"), with the words written that day across its entries.</summary>
    [HttpGet("dates")]
    public async Task<IActionResult> Dates()
    {
        var dates = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.Precision == DatePrecision.Day && e.ContentEncrypted != "")
            .GroupBy(e => e.EntryDate).Select(g => new { Date = g.Key, Words = g.Sum(e => e.WordCount) }).OrderBy(x => x.Date).ToListAsync();
        return Ok(dates.Select(x => new { date = x.Date.ToString("yyyy-MM-dd"), words = x.Words }));
    }

    /// <summary>Every entry of one day, oldest first (the order they were made in).</summary>
    [HttpGet("day/{date}")]
    public async Task<IActionResult> Day(string date)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var key = await entries.KeyAsync(UserId);
        var list = await db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Include(e => e.Photos).Include(e => e.VoiceNotes)
            .Where(e => e.UserId == UserId && e.Precision == DatePrecision.Day && e.EntryDate == d)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync();
        var names = await tags.NamesAsync(UserId, key);
        return Ok(list.Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)));
    }

    /// <summary>
    /// How many range, month and year entries each range, month and year has, for the calendar's markers.
    /// Dates and counts only: no titles or text, so nothing needs decrypting.
    /// </summary>
    [HttpGet("period-dates")]
    public async Task<IActionResult> PeriodDates()
    {
        var rows = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.Precision != DatePrecision.Day)
            .GroupBy(e => new { e.EntryDate, e.Precision, e.PeriodEnd }).Select(g => new { g.Key.EntryDate, g.Key.Precision, g.Key.PeriodEnd, Count = g.Count() })
            .ToListAsync();
        return Ok(rows.OrderBy(r => r.EntryDate).ThenBy(r => Period.Rank(r.Precision))
            .Select(r => new
            {
                period = new Period(r.EntryDate, r.Precision, r.Precision == DatePrecision.Range ? r.PeriodEnd : null).Key,
                precision = r.Precision.ToString().ToLowerInvariant(), count = r.Count,
            }));
    }

    [HttpGet("on-this-day")]
    public async Task<IActionResult> OnThisDay([FromQuery] string date)
    {
        if (!TryDate(date, out var d)) return BadDate();
        var key = await entries.KeyAsync(UserId);
        var list = await db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Include(e => e.Photos).Include(e => e.VoiceNotes)
            .Where(e => e.UserId == UserId && e.Precision == DatePrecision.Day && e.ContentEncrypted != "" && e.EntryDate.Month == d.Month && e.EntryDate.Day == d.Day && e.EntryDate.Year < d.Year)
            .OrderByDescending(e => e.EntryDate).Take(20).ToListAsync();
        var names = await tags.NamesAsync(UserId, key);
        return Ok(list.Select(e => entries.ToDto(key, e, e.Tags, names, e.Ai)));
    }

    [HttpGet("stats")]
    public async Task<IActionResult> Stats([FromQuery] string? today)
    {
        var all = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.ContentEncrypted != "")
            .Select(e => new { e.EntryDate, e.WordCount, e.Precision }).ToListAsync();
        var dates = all.Where(x => x.Precision == DatePrecision.Day).ToList();
        var set = dates.Select(x => x.EntryDate).ToHashSet();
        var t = TryDate(today, out var td) ? td : DateOnly.FromDateTime(DateTime.UtcNow);
        var streak = 0;
        var day = set.Contains(t) ? t : t.AddDays(-1);   // today not written yet doesn't break the streak
        while (set.Contains(day)) { streak++; day = day.AddDays(-1); }
        var goals = await db.Users.AsNoTracking().Where(u => u.Id == UserId).Select(u => new { u.WeekStartsOn, u.GoalDaysPerWeek, u.GoalWordsPerDay }).FirstAsync();
        var goal = WritingGoals.Progress(dates.Select(x => (x.EntryDate, x.WordCount)), t, goals.WeekStartsOn, goals.GoalDaysPerWeek, goals.GoalWordsPerDay);
        return Ok(new
        {
            entries = set.Count,   // days written
            words = all.Sum(x => x.WordCount),
            streak,
            first = dates.Count == 0 ? null : dates.Min(x => x.EntryDate).ToString("yyyy-MM-dd"),
            goal,
        });
    }
}
