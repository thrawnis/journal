using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

public record AskTurn(string Question, string Answer);
/// <param name="ReadAll">Read every entry in the period, whatever the plan says ("Read everything").</param>
public record AskRequest(string Question, List<AskTurn>? History, string? From, string? To, bool ReadAll = false);
/// <summary>An entry the answer drew on. <c>Date</c> is the entry's date as cited: "2024-03-05", "2024-03" / "2024" for month and year entries, or "2024-03-05/2024-03-09" for a range.</summary>
public record AskSource(string Date, string Snippet, string? Summary, double Score, Guid Id, string Precision, string? Title, bool Blurred = false);
/// <summary>
/// How much of the journal the answer is based on. <c>Approach</c>: "lookup" (the best matches) or "all" (every entry
/// the plan selected). <c>Read</c> of <c>Matched</c> entries were read, in <c>Parts</c> requests; <c>Summaries</c>:
/// long periods were read from entry summaries where there was one.
/// </summary>
public record AskCoverage(string Approach, int Read, int Matched, int Parts, bool Summaries, bool Ratings);
public record AskResponse(string Answer, List<AskSource> Sources, string? From, string? To, string Method, AskCoverage? Coverage = null);
/// <summary>Where a question has got to: shown while it's being answered.</summary>
public record AskProgress(string Stage, int Done = 0, int Total = 0);

/// <summary>
/// "Ask your journal", in steps, so the answer rests on the entries the question needs (all of them, if need be):
///
/// 1. Plan: the AI is told what the journal holds (how many entries in which years, tag names, whether there are
///    ratings; never any text or journal names) and replies with what to read: the approach ("lookup" for the best
///    matches, "all" for every entry in a period: overviews, counts, trends), date ranges, keywords, tags, whether
///    ratings help, and whether entry summaries are enough for a long period.
/// 2. Gather: the app selects exactly that (the person's own date range wins; private journals not shown stay out).
/// 3. Read: if it fits one request, the AI answers from it. Otherwise it's split into parts that fit the model's
///    context, the AI takes notes from each (keeping dates, and counts exact), notes are combined if they're still too
///    long, and the AI answers from the notes plus exact counts the app worked out itself.
/// The size of a part follows the model (<see cref="AiClient.ContextTokensAsync"/>), and halves if a request turns
/// out too long. Nothing is stored: the conversation lives only in the browser tab.
/// </summary>
public partial class AiAskService(AppDbContext db, IAiClient ai, EntryService entries, TagService tags,
    Microsoft.Extensions.Options.IOptions<AiOptions> options)
{
    /// <summary>At most this many best matches for a lookup.</summary>
    public const int MaxLookup = 60;
    /// <summary>At most this many parts (requests) for reading everything; past that, the best matches within it.</summary>
    public const int MaxParts = 40;
    /// <summary>Past this many parts of full text, entries are read from their summaries where they have one.</summary>
    public const int SummariesAfterParts = 12;
    public const int MaxSourcesReturned = 300;
    private const int MinBudget = 2500;
    private readonly AiOptions _o = options.Value;
    private IAiClient Ai => ai;

    // ---- 1. Plan ----

    public record DateRange(DateOnly? From, DateOnly? To);

    public record Plan(string Approach, List<DateRange> Ranges, List<string> Keywords, List<string> Tags,
        bool Starred = false, bool Ratings = false, bool Summaries = false, string? Focus = null)
    {
        public static Plan Fallback => new("lookup", [], [], []);
        /// <summary>The whole span the ranges cover (null at an open end).</summary>
        public DateOnly? From => Ranges.Count == 0 || Ranges.Any(r => r.From is null) ? null : Ranges.Min(r => r.From);
        public DateOnly? To => Ranges.Count == 0 || Ranges.Any(r => r.To is null) ? null : Ranges.Max(r => r.To);
        public bool All => Approach == "all";
    }

    public static string PlanPrompt(DateOnly today, string catalog, bool ratings) =>
        "You make a search plan for answering a question about someone's personal journal. You can't see the journal: " +
        "you tell the journal app what to read, and it will give exactly that to the AI that answers. Today is " +
        today.ToString("dddd, yyyy-MM-dd", CultureInfo.InvariantCulture) + ".\n\n" +
        "What the journal holds:\n" + catalog + "\n\n" +
        "Reply with JSON only: {\"approach\": \"lookup\" or \"all\", \"ranges\": [{\"from\": \"YYYY-MM-DD\" or null, \"to\": \"YYYY-MM-DD\" or null}], " +
        "\"keywords\": string[], \"tags\": string[], \"starred\": boolean, " + (ratings ? "\"ratings\": boolean, " : "") +
        "\"detail\": \"full\" or \"summaries\", \"focus\": string}.\n" +
        "- approach \"lookup\": the question is about particular things (when did X happen, what happened at Y, who is Z); the app reads the entries that best match.\n" +
        "- approach \"all\": the answer needs every entry in a period: summaries and overviews (\"summarize my year\"), counts (\"how often\", \"how many times\"), " +
        "lists (\"every time\", \"all the places\"), trends, patterns, changes over time, comparisons, or a time like \"last week\". The app then reads every entry in the ranges.\n" +
        "- ranges: the periods the question names or implies (\"last summer\", \"in 2023\", \"since March\"); several are allowed (e.g. two years to compare). [] means the whole journal.\n" +
        "- keywords: up to 12 words or short phrases likely to appear in relevant entries, with synonyms (for \"exercise\": run, gym, walk, workout). No stop-words.\n" +
        "- tags: names copied exactly from the tag list above that relate to the question; [] if none.\n" +
        "- starred: true only if the question is about entries the person starred (favorites).\n" +
        (ratings ? "- ratings: true if the person's 1–5 rating of each day would help (mood, good or bad days, how things went).\n" : "") +
        "- detail: \"summaries\" when a short summary of each entry is enough (a broad overview of a long period); otherwise \"full\".\n" +
        "- focus: one sentence on what to look for in each entry.";

    public static Plan ParsePlan(string reply)
    {
        var json = AiClient.ExtractJson(reply);
        if (json is null) return Plan.Fallback;
        static DateOnly? D(JsonNode? n) =>
            n is JsonValue v && v.TryGetValue<string>(out var s) &&
            DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        static DateRange? R(DateOnly? from, DateOnly? to) =>
            from is null && to is null ? null : from > to ? new DateRange(to, from) : new DateRange(from, to);
        static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;
        static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        static List<string> L(JsonNode? n, int max) => (n as JsonArray)?
            .Select(S).Where(s => !string.IsNullOrEmpty(s) && s!.Length <= 40).Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList() ?? [];

        var ranges = new List<DateRange>();
        if (json["ranges"] is JsonArray list)
            ranges.AddRange(list.OfType<JsonObject>().Select(r => R(D(r["from"]), D(r["to"]))).OfType<DateRange>().Take(6));
        else if (R(D(json["from"]), D(json["to"])) is { } one) ranges.Add(one);
        var focus = S(json["focus"]);
        return new Plan(S(json["approach"]) == "all" ? "all" : "lookup", ranges, L(json["keywords"], 12), L(json["tags"], 12),
            B(json["starred"]), B(json["ratings"]), S(json["detail"]) == "summaries",
            string.IsNullOrEmpty(focus) ? null : focus.Length > 300 ? focus[..300] : focus);
    }

    /// <summary>What the planner is told about the journal: counts, years, tag names. No text, no journal names.</summary>
    private async Task<(string text, int ratingDays)> CatalogAsync(ApplicationUser user, TagNames names, CancellationToken ct)
    {
        var q = db.Entries.AsNoTracking().Where(e => e.UserId == user.Id && e.ContentEncrypted != "");
        var years = await q.GroupBy(e => e.EntryDate.Year).Select(g => new { Year = g.Key, Count = g.Count() }).OrderBy(g => g.Year).ToListAsync(ct);
        if (years.Count == 0) return ("The journal is empty.", 0);
        var first = await q.MinAsync(e => e.EntryDate, ct);
        var last = await q.MaxAsync(e => e.PeriodEnd, ct);
        var starred = await q.CountAsync(e => e.Starred, ct);
        var tagCounts = await q.SelectMany(e => e.Tags).GroupBy(t => t.TagId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var ratingDays = user.MoodEnabled ? await db.DayRatings.CountAsync(r => r.UserId == user.Id, ct) : 0;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{years.Sum(y => y.Count)} entries, from {first:yyyy-MM-dd} to {last:yyyy-MM-dd}. Entries per year: ")
          .Append(string.Join(", ", years.Select(y => $"{y.Year}: {y.Count}"))).Append('.');
        if (starred > 0) sb.Append(CultureInfo.InvariantCulture, $" Starred entries: {starred}.");
        if (ratingDays > 0) sb.Append(CultureInfo.InvariantCulture, $" Days rated 1–5: {ratingDays}.");
        // Journals are never shown to the AI, not even by name.
        var topics = tagCounts.Where(t => !names.Journals.ContainsKey(t.Key) && names.ContainsKey(t.Key))
            .OrderByDescending(t => t.Count).Take(150).Select(t => $"{names[t.Key]} ({t.Count})").ToList();
        if (topics.Count > 0) sb.Append("\nTags (number of entries): ").Append(string.Join(", ", topics)).Append('.');
        return (sb.ToString(), ratingDays);
    }

    private async Task<Plan> PlanAsync(string question, List<AskTurn>? history, DateOnly today, string catalog, bool ratings, CancellationToken ct)
    {
        try
        {
            var context = new StringBuilder();
            foreach (var t in (history ?? []).TakeLast(2))
                context.Append("Earlier question: ").Append(Trim(t.Question, 500)).Append("\nEarlier answer: ").Append(Trim(t.Answer, 800)).Append('\n');
            var reply = await ai.ChatAsync([new ChatMessage("system", PlanPrompt(today, catalog, ratings)), new ChatMessage("user", context + "Question: " + question)], json: true, ct);
            return ParsePlan(reply);
        }
        catch (AiUnavailableException) { return Plan.Fallback; }   // fall back to the question's own words
    }

    // ---- The question ----

    public static string Validate(string? question)
    {
        var q = (question ?? "").Trim();
        if (q.Length == 0) throw new ArgumentException("Ask a question first.");
        if (q.Length > 2000) throw new ArgumentException("That question is too long.");
        return q;
    }

    public async Task<AskResponse> AskAsync(ApplicationUser user, AskRequest request, Action<AskProgress>? progress = null, CancellationToken ct = default)
    {
        var question = Validate(request.Question);
        progress ??= _ => { };
        var today = UserClock.Today(user.TimeZoneId);
        var key = await entries.KeyAsync(user.Id);
        var tagNames = await tags.NamesAsync(user.Id, key);

        // 1. Plan.
        progress(new AskProgress("Working out what to read"));
        var (catalog, ratingDays) = await CatalogAsync(user, tagNames, ct);
        var plan = await PlanAsync(question, request.History, today, catalog, ratingDays > 0, ct);
        if (request.ReadAll) plan = plan with { Approach = "all" };
        var ownRange = ParseDate(request.From) is not null || ParseDate(request.To) is not null;
        var ranges = ownRange ? [new DateRange(ParseDate(request.From), ParseDate(request.To))] : plan.Ranges;
        var keywords = plan.Keywords.Concat(QuestionWords(question)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // 2. Gather.
        progress(new AskProgress("Finding the entries"));
        var candidates = await Candidates(user.Id, ranges, plan.Starred, ct);
        if (candidates.Count == 0 && !ownRange && (ranges.Count > 0 || plan.Starred))
        {
            // The plan's dates found nothing: look everywhere instead.
            ranges = [];
            plan = plan with { Starred = false };
            candidates = await Candidates(user.Id, ranges, false, ct);
        }
        var useRatings = plan.Ratings && ratingDays > 0;
        var ratings = useRatings ? await entries.MoodsAsync(user.Id, candidates.Where(e => e.Precision == DatePrecision.Day).Select(e => e.EntryDate)) : [];
        var planTags = plan.Tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hashtags = await tags.HashtagsAsync(user.Id, key);
        var docs = candidates.Select(e =>
        {
            var markdown = entries.Decrypt(key, e);
            var plain = Blur.StripMarks(MarkdownText.ToPlainText(JournalSections.WithoutHashtags(markdown, hashtags)));   // (journal names aren't sent)
            var summary = EntryService.CurrentSummary(key, e, e.Ai);
            var entryTags = e.Tags.Where(t => !tagNames.Journals.ContainsKey(t.TagId)).Select(t => tagNames.GetValueOrDefault(t.TagId)).OfType<string>().ToList();
            var title = e.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, e);
            return new Doc(e, plain, summary, SearchService.Fold(plain + " " + summary + " " + string.Join(" ", entryTags) + " " + title),
                string.IsNullOrEmpty(title) ? null : title, Blur.Shows(e, markdown),
                entryTags.Any(planTags.Contains), e.Precision == DatePrecision.Day ? ratings.GetValueOrDefault(e.EntryDate) : 0);
        }).Where(d => d.Plain.Length > 0).ToList();

        var method = "keywords";
        float[]? qv = null;
        if (user.AiSearch && ai.EmbeddingsConfigured && docs.Any(d => d.Entry.Ai?.EmbeddingEncrypted is not null))
        {
            try { qv = (await ai.EmbedAsync([question], ct))[0]; method = "semantic"; }
            catch (AiUnavailableException) { qv = null; }
        }
        var terms = Terms(keywords);
        var ranked = Rank(docs, terms, qv, key, today, narrowRange: ranges.Count > 0 || plan.All);

        // 3. Read.
        var budget = await BudgetAsync(ct);
        var reader = new Reader(this, question, request.History, today, plan, terms, docs.Count, ranges);
        var (answer, read, parts, summaries) = await reader.RunAsync(ranked, budget, progress, ct);

        var cited = CitedDates(answer);
        var sources = read
            .Select(c => new AskSource(Period.Of(c.doc.Entry).Key,
                SearchService.Snippet(c.doc.Plain, FindAny(SearchService.Fold(c.doc.Plain), terms)).snippet,
                c.doc.Summary, Math.Round(c.score, 3), c.doc.Entry.Id, c.doc.Entry.Precision.ToString().ToLowerInvariant(), c.doc.Title, c.doc.Blurred))
            .OrderByDescending(s => cited.Contains(s.Date)).ThenByDescending(s => plan.All ? 0 : s.Score).ThenByDescending(s => s.Date, StringComparer.Ordinal)
            .Take(MaxSourcesReturned).ToList();
        var span = ranges.Count == 0 ? new DateRange(null, null)
            : new DateRange(ranges.Any(r => r.From is null) ? null : ranges.Min(r => r.From), ranges.Any(r => r.To is null) ? null : ranges.Max(r => r.To));
        return new AskResponse(answer, sources, span.From?.ToString("yyyy-MM-dd"), span.To?.ToString("yyyy-MM-dd"), method,
            new AskCoverage(plan.Approach, read.Count, docs.Count, parts, summaries, useRatings));
    }

    /// <summary>How much journal text one request may carry: set in .env, else from the model's context size.</summary>
    private async Task<int> BudgetAsync(CancellationToken ct)
    {
        if (_o.MaxContextChars > 0) return Math.Max(MinBudget, _o.MaxContextChars);
        var tokens = await ai.ContextTokensAsync(ct);
        // About 3.5 characters a token, and a little over half the context for journal text: the rest is for the
        // instructions, the earlier conversation and the reply.
        return tokens is int t ? Math.Clamp((int)(t * 3.5 * 0.55), MinBudget, 400_000) : AiOptions.DefaultContextChars;
    }

    private sealed record Doc(JournalEntry Entry, string Plain, string? Summary, string Folded, string? Title = null, bool Blurred = false,
        bool Tagged = false, int Rating = 0);

    private async Task<List<JournalEntry>> Candidates(string userId, List<DateRange> ranges, bool starred, CancellationToken ct)
    {
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Where(e => e.UserId == userId && e.ContentEncrypted != "");
        if (starred) q = q.Where(e => e.Starred);
        if (ranges.Count > 0)
        {
            // The whole span in SQL, then each range (month and year entries count for any range they overlap).
            if (ranges.All(r => r.From is not null)) { var f = ranges.Min(r => r.From)!.Value; q = q.Where(e => e.PeriodEnd >= f); }
            if (ranges.All(r => r.To is not null)) { var t = ranges.Max(r => r.To)!.Value; q = q.Where(e => e.EntryDate <= t); }
        }
        var list = await q.OrderByDescending(e => e.EntryDate).Take(20_000).ToListAsync(ct);
        return ranges.Count <= 1 ? list
            : list.Where(e => ranges.Any(r => (r.From is null || e.PeriodEnd >= r.From) && (r.To is null || e.EntryDate <= r.To))).ToList();
    }

    private static List<SearchService.Term> Terms(List<string> keywords) =>
        keywords.Select(k => SearchService.ParseQuery(k.Contains(' ') ? $"\"{k}\"" : k).Include.FirstOrDefault()).OfType<SearchService.Term>().ToList();

    private static List<(Doc doc, double score)> Rank(List<Doc> docs, List<SearchService.Term> terms, float[]? qv, UserKey key, DateOnly today, bool narrowRange)
    {
        var scored = new List<(Doc, double)>();
        foreach (var d in docs)
        {
            double keywordScore = 0;
            foreach (var t in terms)
            {
                var n = SearchService.Find(d.Folded, t).Count;
                if (n > 0) keywordScore += 1 + Math.Log(n);
            }
            keywordScore = terms.Count == 0 ? 0 : keywordScore / terms.Count;
            if (d.Tagged) keywordScore += 0.5;

            double semantic = 0;
            if (qv is not null && d.Entry.Ai?.EmbeddingEncrypted is string embedding)
            {
                try { semantic = Vectors.Cosine(qv, Vectors.FromBytes(key.DecryptBytes(embedding, Purpose.Embedding))); }
                catch (System.Security.Cryptography.CryptographicException) { semantic = 0; }
            }
            var ageDays = Math.Max(0, today.DayNumber - d.Entry.EntryDate.DayNumber);
            var recency = 0.05 / (1 + ageDays / 365.0);
            var score = qv is not null ? semantic * 1.0 + keywordScore * 0.35 + recency : keywordScore + recency;
            // With a date range and no matches, every entry in the range is still relevant ("what did I do last week?").
            if (narrowRange && score <= recency) score = recency + 0.01;
            if (score > recency || narrowRange || qv is not null) scored.Add((d, score));
        }
        return scored.OrderByDescending(s => s.Item2).ToList();
    }

    // ---- 3. Reading ----

    public static string AnswerSystemPrompt(DateOnly today) =>
        "You are a thoughtful assistant answering questions about the user's own private journal. Today is " +
        today.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture) + ". " +
        "Use ONLY the journal material provided. Speak to the user as \"you\". Cite the entries you use with their " +
        "dates in square brackets, like [2024-03-05]; entries dated only to a month or a year are cited like [2024-03] or [2024], and entries covering a range of days like [2024-03-05/2024-03-09]. " +
        "If the material doesn't contain the answer, say so plainly and don't guess. When the app says it read only part of the journal, say what the answer is based on. " +
        "For counts, use the exact counts given rather than estimating. Be warm and specific; use short paragraphs or bullet points, and be as complete as the question needs. Never invent events.";

    public static string NotesPrompt(DateOnly today, int part, int parts, string? focus) =>
        $"You are reading part {part} of {parts} of someone's private journal, to help answer their question. Today is " +
        today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ". " +
        "Write notes on everything in these entries that helps answer it: events, people, places, feelings, numbers, and each time something happens. " +
        "Start each point with the entry's date in square brackets exactly as in its header, like [2024-03-05], [2024-03], [2024] or [2024-03-05/2024-03-09]. " +
        "Keep counts exact: list every occurrence with its date rather than saying \"often\". Use only these entries; add nothing of your own. " +
        "If nothing in them is relevant, reply with exactly: NOTHING RELEVANT. No introduction." +
        (focus is null ? "" : " Look especially for: " + focus);

    public const string CombinePrompt =
        "These are notes taken while reading parts of someone's journal to answer their question. Combine them into one shorter set of notes: " +
        "keep every point that helps answer the question with its date in square brackets, merge repeats, and keep counts exact (list occurrences with dates). " +
        "Add nothing that isn't in the notes. No introduction.";

    public const string NothingRelevant = "NOTHING RELEVANT";

    private sealed class Reader(AiAskService s, string question, List<AskTurn>? history, DateOnly today, Plan plan,
        List<SearchService.Term> terms, int matched, List<DateRange> ranges)
    {
        public async Task<(string answer, List<(Doc doc, double score)> read, int parts, bool summaries)> RunAsync(
            List<(Doc doc, double score)> ranked, int budget, Action<AskProgress> progress, CancellationToken ct)
        {
            while (true)
            {
                try
                {
                    var (read, blocks, summaries) = Choose(ranked, budget);
                    var parts = Pack(blocks, budget);
                    var stats = Stats(read);
                    string answer;
                    if (parts.Count <= 1)
                    {
                        progress(new AskProgress("Writing the answer"));
                        answer = await AnswerAsync("Journal entries", string.Join("\n", parts.FirstOrDefault() ?? []), read.Count, 1, stats, ct);
                    }
                    else
                    {
                        var notes = new List<string>();
                        for (var i = 0; i < parts.Count; i++)
                        {
                            progress(new AskProgress("Reading your journal", i + 1, parts.Count));
                            var reply = await s.Ai.ChatAsync([
                                new ChatMessage("system", NotesPrompt(today, i + 1, parts.Count, plan.Focus)),
                                new ChatMessage("user", $"Question: {question}\n\nEntries:\n\n{string.Join("\n", parts[i])}"),
                            ], json: false, ct, whole: true);
                            if (!reply.Contains(NothingRelevant, StringComparison.OrdinalIgnoreCase) || reply.Length > NothingRelevant.Length + 40)
                                notes.Add(reply.Trim());
                        }
                        notes = await CombineAsync(notes, budget, progress, ct);
                        progress(new AskProgress("Writing the answer"));
                        answer = await AnswerAsync($"Notes taken while reading the journal in {parts.Count} parts",
                            notes.Count == 0 ? "(Nothing relevant was found.)" : string.Join("\n\n", notes), read.Count, parts.Count, stats, ct);
                    }
                    return (answer, read, parts.Count, summaries);
                }
                catch (AiUnavailableException ex) when (ex.TooLong && budget > MinBudget)
                {
                    budget = Math.Max(MinBudget, budget / 2);   // the model takes less than it seemed: read in smaller parts
                }
            }
        }

        /// <summary>Which entries to read, and each one's text as the AI will see it.</summary>
        private (List<(Doc doc, double score)> read, List<string> blocks, bool summaries) Choose(List<(Doc doc, double score)> ranked, int budget)
        {
            var cap = Math.Clamp(budget / 2, 1500, 12_000);   // one entry never takes more than half a part
            if (!plan.All)
            {
                // The best matches, up to about two requests' worth.
                var read = new List<(Doc, double)>();
                var used = 0;
                foreach (var r in ranked)
                {
                    if (read.Count >= MaxLookup || (used >= budget * 2 && read.Count > 0)) break;
                    read.Add(r);
                    used += Math.Min(r.doc.Plain.Length, cap) + 80;
                }
                return (read, InDateOrder(read).Select(r => Block(r.doc, false, cap)).ToList(), false);
            }

            // Everything selected: in full if that's a reasonable number of requests, else from summaries where there are any.
            var all = ranked.ToList();
            var full = all.Sum(r => Math.Min(r.doc.Plain.Length, cap) + 80);
            var summaries = plan.Summaries || full > budget * SummariesAfterParts;
            var blocks = InDateOrder(all).Select(r => (r, text: Block(r.doc, summaries, cap))).ToList();
            if (blocks.Sum(b => b.text.Length) <= budget * MaxParts) return (InDateOrder(all), blocks.Select(b => b.text).ToList(), summaries);

            // Too much even so: the best matches that fit.
            var kept = new List<(Doc, double)>();
            var total = 0;
            foreach (var r in all)
            {
                var len = Block(r.doc, summaries, cap).Length;
                if (total + len > budget * MaxParts) break;
                kept.Add(r);
                total += len;
            }
            var ordered = InDateOrder(kept);
            return (ordered, ordered.Select(r => Block(r.doc, summaries, cap)).ToList(), summaries);
        }

        private static List<(Doc doc, double score)> InDateOrder(IEnumerable<(Doc doc, double score)> list) =>
            list.OrderBy(c => c.doc.Entry.EntryDate).ThenBy(c => Period.Rank(c.doc.Entry.Precision)).ThenBy(c => c.doc.Entry.CreatedAt).ToList();

        private string Block(Doc doc, bool summary, int cap)
        {
            var p = Period.Of(doc.Entry);
            var head = new StringBuilder("=== ").Append(p.Key).Append(" (")
                .Append(p.IsDay ? doc.Entry.EntryDate.ToString("dddd", CultureInfo.InvariantCulture)
                    : p.Precision == DatePrecision.Range ? $"{p.Label}, a range of days" : $"sometime in {p.Label}, no exact day");
            if (doc.Rating > 0) head.Append(CultureInfo.InvariantCulture, $"; day rated {doc.Rating} of 5");
            if (doc.Entry.Starred) head.Append("; starred");
            head.Append(')').Append(string.IsNullOrEmpty(doc.Title) ? "" : $" {doc.Title}").Append(" ===\n");
            var body = summary && doc.Summary is { Length: > 0 } sum ? "Summary: " + sum : Passages(doc.Plain, terms, cap);
            return head.Append(body).Append('\n').ToString();
        }

        private static List<List<string>> Pack(List<string> blocks, int budget)
        {
            var parts = new List<List<string>>();
            var current = new List<string>();
            var used = 0;
            foreach (var b in blocks)
            {
                if (used + b.Length > budget && current.Count > 0) { parts.Add(current); current = []; used = 0; }
                current.Add(b);
                used += b.Length;
            }
            if (current.Count > 0) parts.Add(current);
            return parts;
        }

        /// <summary>Exact numbers the app can give itself, so counts don't rest on the AI's arithmetic.</summary>
        private string Stats(List<(Doc doc, double score)> read)
        {
            if (!plan.All || read.Count == 0) return "";
            var sb = new StringBuilder("Exact counts from the journal app, for the entries read: ");
            var days = read.Where(r => r.doc.Entry.Precision == DatePrecision.Day).ToList();
            sb.Append(CultureInfo.InvariantCulture, $"{read.Count} entries ({days.Select(d => d.doc.Entry.EntryDate).Distinct().Count()} days written about).");
            var months = days.GroupBy(d => d.doc.Entry.EntryDate.ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderBy(g => g.Key).ToList();
            if (months.Count is > 1 and <= 36)
                sb.Append(" Days written about per month: ").Append(string.Join(", ", months.Select(m => $"{m.Key}: {m.Select(d => d.doc.Entry.EntryDate).Distinct().Count()}"))).Append('.');
            var rated = days.Where(d => d.doc.Rating > 0).GroupBy(d => d.doc.Entry.EntryDate).Select(g => g.First().doc.Rating).ToList();
            if (rated.Count > 0)
            {
                sb.Append(CultureInfo.InvariantCulture, $" Day ratings: {rated.Count} days rated, average {rated.Average():0.0} of 5");
                if (months.Count is > 1 and <= 36)
                    sb.Append("; average per month: ").Append(string.Join(", ", months
                        .Select(m => (m.Key, r: m.Where(d => d.doc.Rating > 0).GroupBy(d => d.doc.Entry.EntryDate).Select(g => g.First().doc.Rating).ToList()))
                        .Where(x => x.r.Count > 0).Select(x => $"{x.Key}: {x.r.Average():0.0}")));
                sb.Append('.');
            }
            return sb.ToString();
        }

        private async Task<List<string>> CombineAsync(List<string> notes, int budget, Action<AskProgress> progress, CancellationToken ct)
        {
            // Combine groups of notes until they fit one request (each round at least halves them).
            for (var round = 0; round < 4 && notes.Count > 1 && notes.Sum(n => n.Length) > budget; round++)
            {
                var groups = Pack(notes, budget);
                if (groups.Count >= notes.Count) groups = notes.Chunk(2).Select(c => c.ToList()).ToList();
                var combined = new List<string>();
                for (var i = 0; i < groups.Count; i++)
                {
                    progress(new AskProgress("Combining notes", i + 1, groups.Count));
                    combined.Add((await s.Ai.ChatAsync([
                        new ChatMessage("system", CombinePrompt),
                        new ChatMessage("user", $"Question: {question}\n\nNotes:\n\n{string.Join("\n\n", groups[i])}"),
                    ], json: false, ct, whole: true)).Trim());
                }
                notes = combined;
            }
            return notes;
        }

        private async Task<string> AnswerAsync(string label, string material, int read, int parts, string stats, CancellationToken ct)
        {
            var messages = new List<ChatMessage> { new("system", AnswerSystemPrompt(today)) };
            foreach (var turn in (history ?? []).TakeLast(6))
            {
                messages.Add(new ChatMessage("user", Trim(turn.Question, 2000)));
                messages.Add(new ChatMessage("assistant", Trim(turn.Answer, 4000)));
            }
            var span = ranges.Count == 0 ? "the whole journal"
                : string.Join(" and ", ranges.Select(r => $"{r.From?.ToString("yyyy-MM-dd") ?? "the beginning"} to {r.To?.ToString("yyyy-MM-dd") ?? "today"}"));
            var coverage = read == 0 ? "No journal entries matched this question."
                : plan.All
                    ? read == matched ? $"The app read all {read} entries from {span}." : $"The app read {read} of the {matched} entries from {span} (the best matches; there were too many to read them all)."
                    : $"The app read the {read} entries that best match the question, out of {matched} from {span}.";
            var content = new StringBuilder(coverage).Append('\n');
            if (stats.Length > 0) content.Append(stats).Append('\n');
            content.Append('\n').Append(label).Append(":\n\n").Append(material.Length == 0 ? "(none)" : material).Append("\n\nQuestion: ").Append(question);
            messages.Add(new ChatMessage("user", content.ToString()));
            return await s.Ai.ChatAsync(messages, json: false, ct, whole: true);
        }
    }

    /// <summary>
    /// The parts of a long entry that matter: the first paragraph and those with search words, in order, up to
    /// <paramref name="cap"/> characters; just its beginning when nothing matches.
    /// </summary>
    public static string Passages(string plain, IReadOnlyList<SearchService.Term> terms, int cap)
    {
        if (plain.Length <= cap) return plain;
        var paragraphs = Regex.Split(plain, @"\n\s*\n").Where(p => p.Trim().Length > 0).ToList();
        var picked = new SortedSet<int> { 0 };
        if (terms.Count > 0)
            foreach (var (p, i) in paragraphs.Select((p, i) => (p, i)).Skip(1)
                         .Select(x => (x.i, hits: terms.Sum(t => SearchService.Find(SearchService.Fold(x.p), t).Count)))
                         .Where(x => x.hits > 0).OrderByDescending(x => x.hits).Select(x => (paragraphs[x.i], x.i)))
            {
                if (picked.Sum(j => paragraphs[j].Length + 3) + p.Length > cap) continue;
                picked.Add(i);
            }
        if (picked.Count == 1) return Trim(plain, cap);
        var sb = new StringBuilder();
        var last = -1;
        foreach (var i in picked)
        {
            if (sb.Length > 0) sb.Append(i == last + 1 ? "\n\n" : "\n\n…\n\n");
            sb.Append(paragraphs[i]);
            last = i;
        }
        if (last < paragraphs.Count - 1) sb.Append("\n\n…");
        return sb.Length <= cap + 10 ? sb.ToString() : Trim(sb.ToString(), cap);
    }

    [GeneratedRegex(@"[\p{L}\p{N}']{3,}")] private static partial Regex Word();
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","and","for","are","was","were","what","when","where","who","why","how","did","does","have","has","had","with","that",
        "this","from","about","into","than","then","they","them","their","there","been","being","would","could","should","much",
        "many","any","some","all","most","more","less","your","you","mine","myself","me","my","our","out","over","under","again",
        "ever","times","time","tell","show","give","find","list","which","whom","whose","can","will","just","like","did","not",
    };

    public static List<string> QuestionWords(string question) =>
        Word().Matches(question).Select(m => m.Value).Where(w => !Stop.Contains(w)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();

    private static List<(int, int)> FindAny(string folded, List<SearchService.Term> terms) =>
        terms.SelectMany(t => SearchService.Find(folded, t)).ToList();

    [GeneratedRegex(@"\[(\d{4}(?:-\d{2}(?:-\d{2}(?:/\d{4}-\d{2}-\d{2})?)?)?)\]")] private static partial Regex Citation();
    public static HashSet<string> CitedDates(string answer) => Citation().Matches(answer).Select(m => m.Groups[1].Value).ToHashSet();

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
