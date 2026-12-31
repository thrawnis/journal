using System.Globalization;
using System.Text.RegularExpressions;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public record SearchHit(string Date, string Snippet, List<int[]> Highlights, int Score, int WordCount, List<TagDto> Tags, string? Summary,
    Guid Id, string Precision, string Period, string? Title, bool Starred = false, int? Mood = null, bool Blurred = false);
public record SearchResponse(List<SearchHit> Results, int Total, bool Truncated);

/// <summary>
/// Narrowing beyond words, dates and tags: starred entries only; days rated between
/// <see cref="MoodMin"/> and <see cref="MoodMax"/> (decrypted in memory, like the text);
/// only days or only month and year entries ("days" / "periods"); and written entries
/// without a current AI summary.
/// </summary>
public record SearchFilters(bool Starred = false, int? MoodMin = null, int? MoodMax = null, string? Kind = null, bool NoSummary = false)
{
    public bool Any => Starred || MoodMin is not null || MoodMax is not null || Kind is "days" or "periods" || NoSummary;
}

/// <summary>
/// Keyword search. Content is encrypted, so the database can't search it:
/// the date/tag filters run in the database, then the remaining entries are
/// decrypted in memory and matched. Fine for decades of daily entries.
///
/// Query syntax: words (all must match), "exact phrases", -excluded words,
/// * and ? wildcards, #tag or tag:name. Case and accents are ignored.
/// </summary>
public partial class SearchService(AppDbContext db, EntryService entries, TagService tags)
{
    public const int MaxResults = 300;

    public record Query(List<Term> Include, List<Term> Exclude, List<string> Tags)
    {
        public bool IsEmpty => Include.Count == 0 && Exclude.Count == 0 && Tags.Count == 0;
    }
    public record Term(string Text, Regex? Wildcard);

    [GeneratedRegex(@"(-?)(?:""([^""]*)""|(\S+))")] private static partial Regex Tokens();
    [GeneratedRegex(@"^(?:> ?)+", RegexOptions.Multiline)] private static partial Regex QuoteMarks();

    public static Query ParseQuery(string? q)
    {
        var include = new List<Term>();
        var exclude = new List<Term>();
        var tagNames = new List<string>();
        foreach (Match m in Tokens().Matches(q ?? ""))
        {
            var negate = m.Groups[1].Value == "-";
            var phrase = m.Groups[2].Success;
            var text = phrase ? m.Groups[2].Value.Trim() : m.Groups[3].Value;
            if (text.Length == 0) continue;
            if (!phrase && !negate)
            {
                if (text.StartsWith('#') && text.Length > 1) { tagNames.Add(TagService.Normalize(text)); continue; }
                if (text.StartsWith("tag:", StringComparison.OrdinalIgnoreCase) && text.Length > 4) { tagNames.Add(TagService.Normalize(text[4..])); continue; }
            }
            Regex? wildcard = null;
            if (!phrase && (text.Contains('*') || text.Contains('?')))
            {
                if (text.Trim('*', '?').Length == 0) continue;
                var pattern = Regex.Escape(Fold(text)).Replace(@"\*", @"\w*").Replace(@"\?", @"\w");
                wildcard = new Regex(@"\b" + pattern + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            }
            (negate ? exclude : include).Add(new Term(text, wildcard));
        }
        return new Query(include, exclude, tagNames);
    }

    /// <summary>Lower-case and strip accents, keeping string length unchanged so match positions map back.</summary>
    public static string Fold(string s)
    {
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = char.ToLowerInvariant(chars[i]);
            if (c > 127)
            {
                var d = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
                if (d.Length > 0 && char.IsLetter(d[0])) c = d[0];
            }
            chars[i] = c;
        }
        return new string(chars);
    }

    /// <summary>Positions of a term in folded text.</summary>
    public static List<(int start, int length)> Find(string folded, Term term)
    {
        var hits = new List<(int, int)>();
        if (term.Wildcard is not null)
        {
            try { foreach (Match m in term.Wildcard.Matches(folded)) hits.Add((m.Index, m.Length)); }
            catch (RegexMatchTimeoutException) { }
            return hits;
        }
        var needle = Fold(term.Text);
        for (var i = folded.IndexOf(needle, StringComparison.Ordinal); i >= 0 && hits.Count < 500; i = folded.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            hits.Add((i, needle.Length));
        return hits;
    }

    public async Task<SearchResponse> SearchAsync(string userId, string? q, DateOnly? from, DateOnly? to, List<int>? tagIds, string sort = "date", SearchFilters? filters = null)
    {
        filters ??= new SearchFilters();
        var key = await entries.KeyAsync(userId);
        var query = ParseQuery(q);
        var tagNames = await tags.NamesAsync(userId, key);

        var wantedTagIds = new HashSet<int>(tagIds ?? []);
        foreach (var name in query.Tags)
        {
            var match = tagNames.Where(t => string.Equals(t.Value, name, StringComparison.OrdinalIgnoreCase)).Select(t => t.Key).ToList();
            if (match.Count == 0) return new SearchResponse([], 0, false);   // unknown tag: nothing has it
            wantedTagIds.UnionWith(match);
        }

        var candidates = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Where(e => e.UserId == userId);
        // Month and year entries match any range they overlap.
        if (from is { } f) candidates = candidates.Where(e => e.PeriodEnd >= f);
        if (to is { } t) candidates = candidates.Where(e => e.EntryDate <= t);
        foreach (var id in wantedTagIds) candidates = candidates.Where(e => e.Tags.Any(x => x.TagId == id));
        if (filters.Starred) candidates = candidates.Where(e => e.Starred);
        if (filters.Kind == "days" || filters.MoodMin is not null || filters.MoodMax is not null) candidates = candidates.Where(e => e.Precision == DatePrecision.Day);
        if (filters.Kind == "periods") candidates = candidates.Where(e => e.Precision != DatePrecision.Day);
        // Ratings belong to days (decrypted in memory, like the text).
        var moods = await entries.MoodsAsync(userId);
        if (filters.MoodMin is not null || filters.MoodMax is not null)
        {
            var rated = moods.Where(m => m.Value >= (filters.MoodMin ?? EntryService.MinMood) && m.Value <= (filters.MoodMax ?? EntryService.MaxMood))
                .Select(m => m.Key).ToList();
            candidates = candidates.Where(e => rated.Contains(e.EntryDate));
        }
        if (filters.NoSummary) candidates = candidates.Where(e => e.ContentEncrypted != "" && (e.Ai == null || e.Ai.SummaryEncrypted == null || e.Ai.ProcessedHash != e.ContentHash));
        var list = await candidates.OrderByDescending(e => e.EntryDate).ThenBy(Period.RankOf).ThenByDescending(e => e.CreatedAt).ToListAsync();

        // Hashtag lines aren't searched as writing: the journals they name are, below, like the other tags.
        var hashtags = await tags.HashtagsAsync(userId, key);
        var hits = new List<SearchHit>();
        foreach (var e in list)
        {
            int? mood = e.Precision == DatePrecision.Day && moods.TryGetValue(e.EntryDate, out var m) ? m : null;
            var markdown = entries.Decrypt(key, e);
            var summary = EntryService.CurrentSummary(key, e, e.Ai);
            var title = e.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, e);
            if (markdown.Length == 0 && e.Tags.Count == 0 && string.IsNullOrEmpty(title) && !e.Starred) continue;
            // (Quotes are marked with > in plain text; a search shows only their words.)
            var plain = QuoteMarks().Replace(Blur.StripMarks(MarkdownText.ToPlainText(JournalSections.WithoutHashtags(markdown, hashtags))), "");
            var entryTagNames = e.Tags.Select(x => tagNames.GetValueOrDefault(x.TagId)).OfType<string>().ToList();
            var folded = Fold(plain);
            var foldedExtra = Fold(string.Join(" ", entryTagNames) + " " + (summary ?? "") + " " + title);

            var score = 0;
            var highlights = new List<(int, int)>();
            var ok = true;
            foreach (var term in query.Include)
            {
                var inText = Find(folded, term);
                var inExtra = Find(foldedExtra, term);
                if (inText.Count == 0 && inExtra.Count == 0) { ok = false; break; }
                score += inText.Count * 2 + inExtra.Count;
                highlights.AddRange(inText);
            }
            if (!ok) continue;
            if (query.Exclude.Any(term => Find(folded, term).Count > 0 || Find(foldedExtra, term).Count > 0)) continue;

            var (snippet, ranges) = Snippet(plain, highlights);
            hits.Add(new SearchHit(e.EntryDate.ToString("yyyy-MM-dd"), snippet, ranges, score, e.WordCount,
                EntryService.TagDtos(e.Tags, tagNames),
                summary, e.Id, e.Precision.ToString().ToLowerInvariant(), Period.Of(e).Key, string.IsNullOrEmpty(title) ? null : title, e.Starred, mood, Blur.Shows(e, markdown)));
        }
        if (sort == "relevance") hits = hits.OrderByDescending(h => h.Score).ThenByDescending(h => h.Date, StringComparer.Ordinal).ToList();
        var total = hits.Count;
        return new SearchResponse(hits.Take(MaxResults).ToList(), total, total > MaxResults);
    }

    /// <summary>About 220 characters around the first match, with match ranges relative to the snippet.</summary>
    public static (string snippet, List<int[]> ranges) Snippet(string plain, List<(int start, int length)> hits, int width = 220)
    {
        var text = plain.Replace('\n', ' ');
        if (hits.Count == 0) return (text.Length <= width ? text : text[..width].TrimEnd() + "…", []);
        var first = hits.Min(h => h.start);
        var start = Math.Max(0, first - width / 3);
        if (start > 0) { var sp = text.LastIndexOf(' ', start); start = sp >= 0 && start - sp < 20 ? sp + 1 : start; }
        var end = Math.Min(text.Length, start + width);
        var snippet = text[start..end];
        var ranges = hits.Where(h => h.start >= start && h.start + h.length <= end)
            .OrderBy(h => h.start).Select(h => new[] { h.start - start + (start > 0 ? 1 : 0), h.length }).ToList();
        return ((start > 0 ? "…" : "") + snippet + (end < text.Length ? "…" : ""), ranges);
    }
}
