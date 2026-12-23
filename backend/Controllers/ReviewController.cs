using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>
/// Reviews: a look back at a week, month or year. Counts, words per day, the most-used tags, people and places,
/// starred entries and ratings. No entry text (the AI recap, for people who opted in, goes through Ask).
/// </summary>
[Authorize]
[ApiController]
[Route("api/review")]
public class ReviewController(AppDbContext db, EntryService entries, TagService tags) : ApiControllerBase
{
    /// <summary>The longest review: a year (and a day, for leap years), so one request stays small.</summary>
    public const int MaxDays = 366;

    public record ReviewDay(string Date, int Words, int Entries);
    public record ReviewTag(int Id, string Name, string Kind, int Count, string? Color);
    public record ReviewStarred(Guid Id, string Period, string Precision, string? Title);
    public record ReviewCompare(int DaysWritten, int Words, int Entries);
    public record ReviewDto(
        string From, string To, int Days, int DaysWritten, int Entries, int Words, int LongestStreak, int[] WordsByWeekday,
        List<ReviewDay> PerDay, List<ReviewTag> Tags, List<ReviewTag> People, List<ReviewTag> Places, List<ReviewTag> Journals,
        List<ReviewStarred> Starred, Dictionary<string, int> Moods, double? AverageMood, ReviewCompare? Previous);

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string from, [FromQuery] string to, [FromQuery] string? compareFrom, [FromQuery] string? compareTo)
    {
        if (!EntriesController.TryDate(from, out var f) || !EntriesController.TryDate(to, out var t)) return Problem400("Dates look like 2026-12-02.");
        if (t < f) return Problem400("The end comes before the start.");
        if (t.DayNumber - f.DayNumber + 1 > MaxDays) return Problem400("Choose at most a year.");

        // Every entry that overlaps the period (trashed and hidden private journals are left out by the query filter).
        var list = await db.Entries.AsNoTracking().Include(e => e.Tags)
            .Where(e => e.UserId == UserId && e.ContentEncrypted != "" && e.EntryDate <= t && e.PeriodEnd >= f)
            .ToListAsync();
        var days = list.Where(e => e.Precision == DatePrecision.Day).ToList();

        var perDay = days.GroupBy(e => e.EntryDate).OrderBy(g => g.Key)
            .Select(g => new ReviewDay(g.Key.ToString("yyyy-MM-dd"), g.Sum(e => e.WordCount), g.Count())).ToList();
        var written = days.Select(e => e.EntryDate).ToHashSet();
        var longest = 0;
        for (var (d, run) = (f, 0); d <= t; d = d.AddDays(1))
        {
            run = written.Contains(d) ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        var byWeekday = new int[7];
        foreach (var e in days) byWeekday[(int)e.EntryDate.DayOfWeek] += e.WordCount;

        var key = await entries.KeyAsync(UserId);
        var names = await tags.NamesAsync(UserId, key);
        var tagIds = list.SelectMany(e => e.Tags.Select(x => x.TagId).Distinct()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var tagRows = await db.Tags.AsNoTracking().Where(x => x.UserId == UserId && tagIds.Keys.Contains(x.Id)).ToListAsync();
        List<ReviewTag> Top(TagKind kind, int take) => tagRows.Where(x => x.Kind == kind && names.ContainsKey(x.Id))
            .Select(x => new ReviewTag(x.Id, names[x.Id], kind.ToString().ToLowerInvariant(), tagIds[x.Id], kind == TagKind.Journal ? names.Journals.GetValueOrDefault(x.Id) : null))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(take).ToList();

        var starred = list.Where(e => e.Starred).OrderBy(e => e.EntryDate).ThenBy(e => Period.Rank(e.Precision)).Take(100)
            .Select(e => new ReviewStarred(e.Id, Period.Of(e).Key, e.Precision.ToString().ToLowerInvariant(),
                e.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, e))).ToList();

        var moods = (await entries.MoodsAsync(UserId)).Where(m => m.Key >= f && m.Key <= t).ToList();
        var moodCounts = moods.GroupBy(m => m.Value).OrderBy(g => g.Key).ToDictionary(g => g.Key.ToString(), g => g.Count());

        ReviewCompare? previous = null;
        if (EntriesController.TryDate(compareFrom, out var pf) && EntriesController.TryDate(compareTo, out var pt) && pf <= pt && pt.DayNumber - pf.DayNumber < MaxDays)
        {
            var prev = await db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.ContentEncrypted != "" && e.EntryDate <= pt && e.PeriodEnd >= pf)
                .Select(e => new { e.EntryDate, e.Precision, e.WordCount }).ToListAsync();
            var prevDays = prev.Where(e => e.Precision == DatePrecision.Day).ToList();
            previous = new ReviewCompare(prevDays.Select(e => e.EntryDate).Distinct().Count(), prev.Sum(e => e.WordCount), prev.Count);
        }

        return Ok(new ReviewDto(
            f.ToString("yyyy-MM-dd"), t.ToString("yyyy-MM-dd"), t.DayNumber - f.DayNumber + 1, written.Count, list.Count, list.Sum(e => e.WordCount), longest, byWeekday,
            perDay, Top(TagKind.Topic, 12), Top(TagKind.Person, 8), Top(TagKind.Place, 8), Top(TagKind.Journal, 12),
            starred, moodCounts, moods.Count == 0 ? null : Math.Round(moods.Average(m => m.Value), 1), previous));
    }
}
