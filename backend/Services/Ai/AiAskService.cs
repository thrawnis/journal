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
public record AskRequest(string Question, List<AskTurn>? History, string? From, string? To);
/// <summary>An entry the answer drew on. <c>Date</c> is the entry's date as cited: "2024-03-05", "2024-03" / "2024" for month and year entries, or "2024-03-05/2024-03-09" for a range.</summary>
public record AskSource(string Date, string Snippet, string? Summary, double Score, Guid Id, string Precision, string? Title, bool Blurred = false);
public record AskResponse(string Answer, List<AskSource> Sources, string? From, string? To, string Method);

/// <summary>
/// "Ask your journal": finds the entries that matter for a question, then
/// asks the AI to answer from them only, citing dates.
///
/// 1. Plan: the AI turns the question into a date range and search words
///    ("last summer", "when did I start running?") — today's date is given.
/// 2. Retrieve: semantic ranking with embeddings when the server has an
///    embedding model, blended with keyword matches and recency.
/// 3. Answer: the chosen entries (dated) go to the AI with instructions to
///    use nothing else and to cite [YYYY-MM-DD].
/// Nothing is stored: the conversation lives only in the browser tab.
/// </summary>
public partial class AiAskService(AppDbContext db, IAiClient ai, EntryService entries, TagService tags,
    Microsoft.Extensions.Options.IOptions<AiOptions> options)
{
    public const int MaxSources = 14;
    private readonly AiOptions _o = options.Value;

    public record Plan(DateOnly? From, DateOnly? To, List<string> Keywords);

    public static string PlanPrompt(DateOnly today) =>
        "You turn a question about someone's personal journal into a search plan. Today is " +
        today.ToString("dddd, yyyy-MM-dd", CultureInfo.InvariantCulture) + ". Reply with JSON only: " +
        "{\"from\": \"YYYY-MM-DD\" or null, \"to\": \"YYYY-MM-DD\" or null, \"keywords\": string[]}. " +
        "Set from/to only when the question names or implies a time (\"last week\", \"in 2023\", \"last Christmas\", \"this summer\"). " +
        "Keywords: up to 8 single words or short phrases likely to appear in relevant entries, including synonyms " +
        "(e.g. for \"exercise\": run, gym, walk, workout). No stop-words.";

    public static Plan ParsePlan(string reply)
    {
        var json = AiClient.ExtractJson(reply);
        if (json is null) return new Plan(null, null, []);
        static DateOnly? D(JsonNode? n) =>
            n is JsonValue v && v.TryGetValue<string>(out var s) &&
            DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var from = D(json["from"]);
        var to = D(json["to"]);
        if (from > to) (from, to) = (to, from);
        var keywords = (json["keywords"] as JsonArray)?
            .Select(k => k is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null)
            .Where(s => !string.IsNullOrEmpty(s) && s!.Length <= 40).Select(s => s!).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList() ?? [];
        return new Plan(from, to, keywords);
    }

    public static string AnswerSystemPrompt(DateOnly today) =>
        "You are a thoughtful assistant answering questions about the user's own private journal. Today is " +
        today.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture) + ". " +
        "Use ONLY the journal entries provided. Speak to the user as \"you\". Cite the entries you use with their " +
        "dates in square brackets, like [2024-03-05]; entries dated only to a month or a year are cited like [2024-03] or [2024], and entries covering a range of days like [2024-03-05/2024-03-09]. If the entries don't contain the answer, say so plainly and " +
        "don't guess. Be concise, warm and specific; use short paragraphs or bullet points. Never invent events.";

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

    public async Task<AskResponse> AskAsync(ApplicationUser user, AskRequest request, CancellationToken ct = default)
    {
        var question = (request.Question ?? "").Trim();
        if (question.Length == 0) throw new ArgumentException("Ask a question first.");
        if (question.Length > 2000) throw new ArgumentException("That question is too long.");
        var today = UserClock.Today(user.TimeZoneId);
        var key = await entries.KeyAsync(user.Id);

        // 1. Plan (date range + search words). The user's own date range wins.
        DateOnly? from = ParseDate(request.From), to = ParseDate(request.To);
        var planned = await PlanAsync(question, request.History, today, ct);
        var method = "keywords";
        if (from is null && to is null) { from = planned.From; to = planned.To; }
        var keywords = planned.Keywords.Concat(QuestionWords(question)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // 2. Retrieve.
        var candidates = await Candidates(user.Id, from, to, ct);
        if (candidates.Count == 0 && (from is not null || to is not null) && request.From is null && request.To is null)
        {
            // The planner's dates found nothing: look everywhere instead.
            from = to = null;
            candidates = await Candidates(user.Id, null, null, ct);
        }
        var tagNames = await tags.NamesAsync(user.Id, key);
        var docs = candidates.Select(e =>
        {
            var markdown = entries.Decrypt(key, e);
            var plain = Blur.StripMarks(MarkdownText.ToPlainText(markdown));
            var summary = EntryService.CurrentSummary(key, e, e.Ai);
            var tagText = string.Join(" ", e.Tags.Select(t => tagNames.GetValueOrDefault(t.TagId)));
            var title = e.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, e);
            return new Doc(e, plain, summary, SearchService.Fold(plain + " " + summary + " " + tagText + " " + title), string.IsNullOrEmpty(title) ? null : title, Blur.Shows(e, markdown));
        }).Where(d => d.Plain.Length > 0).ToList();

        float[]? qv = null;
        if (user.AiSearch && ai.EmbeddingsConfigured && docs.Any(d => d.Entry.Ai?.EmbeddingEncrypted is not null))
        {
            try { qv = (await ai.EmbedAsync([question], ct))[0]; method = "semantic"; }
            catch (AiUnavailableException) { qv = null; }
        }
        var ranked = Rank(docs, keywords, qv, key, today, narrowRange: from is not null || to is not null);
        var chosen = Fit(ranked, _o.MaxContextChars);

        // 3. Answer.
        var context = new StringBuilder();
        if (chosen.Count == 0) context.Append("(No journal entries matched this question.)");
        foreach (var (doc, _) in chosen.OrderBy(c => c.doc.Entry.EntryDate).ThenByDescending(c => Period.Rank(c.doc.Entry.Precision)))
        {
            var p = Period.Of(doc.Entry);
            context.Append("=== ").Append(p.Key).Append(" (")
                   .Append(p.IsDay ? doc.Entry.EntryDate.ToString("dddd", CultureInfo.InvariantCulture)
                       : p.Precision == DatePrecision.Range ? $"{p.Label}, a range of days" : $"sometime in {p.Label}, no exact day")
                   .Append(')').Append(string.IsNullOrEmpty(doc.Title) ? "" : $" {doc.Title}").Append(" ===\n");
            context.Append(Trim(doc.Plain, PerEntryChars(chosen.Count))).Append("\n\n");
        }
        var messages = new List<ChatMessage> { new("system", AnswerSystemPrompt(today)) };
        foreach (var turn in (request.History ?? []).TakeLast(6))
        {
            messages.Add(new ChatMessage("user", Trim(turn.Question, 2000)));
            messages.Add(new ChatMessage("assistant", Trim(turn.Answer, 4000)));
        }
        var range = from is not null || to is not null ? $" (searching {from?.ToString("yyyy-MM-dd") ?? "the beginning"} to {to?.ToString("yyyy-MM-dd") ?? "today"})" : "";
        messages.Add(new ChatMessage("user", $"Journal entries{range}:\n\n{context}\nQuestion: {question}"));
        var answer = await ai.ChatAsync(messages, json: false, ct);

        var sources = chosen.OrderByDescending(c => c.score)
            .Select(c => new AskSource(Period.Of(c.doc.Entry).Key,
                SearchService.Snippet(c.doc.Plain, FindAny(SearchService.Fold(c.doc.Plain), keywords)).snippet,
                c.doc.Summary, Math.Round(c.score, 3), c.doc.Entry.Id, c.doc.Entry.Precision.ToString().ToLowerInvariant(), c.doc.Title, c.doc.Blurred))
            .ToList();
        // Sources the answer actually cites come first.
        var cited = CitedDates(answer);
        sources = sources.OrderByDescending(s => cited.Contains(s.Date)).ThenByDescending(s => s.Score).ToList();
        return new AskResponse(answer, sources, from?.ToString("yyyy-MM-dd"), to?.ToString("yyyy-MM-dd"), method);
    }

    private sealed record Doc(JournalEntry Entry, string Plain, string? Summary, string Folded, string? Title = null, bool Blurred = false);

    private async Task<Plan> PlanAsync(string question, List<AskTurn>? history, DateOnly today, CancellationToken ct)
    {
        try
        {
            var context = history is { Count: > 0 } ? $"Earlier question: {Trim(history[^1].Question, 500)}\n" : "";
            var reply = await ai.ChatAsync([new ChatMessage("system", PlanPrompt(today)), new ChatMessage("user", context + "Question: " + question)], json: true, ct);
            return ParsePlan(reply);
        }
        catch (AiUnavailableException) { return new Plan(null, null, []); }   // fall back to the question's own words
    }

    private Task<List<JournalEntry>> Candidates(string userId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Where(e => e.UserId == userId && e.ContentEncrypted != "");
        if (from is { } f) q = q.Where(e => e.PeriodEnd >= f);   // month and year entries count for any range they overlap
        if (to is { } t) q = q.Where(e => e.EntryDate <= t);
        return q.OrderByDescending(e => e.EntryDate).Take(20_000).ToListAsync(ct);
    }

    private static List<(Doc doc, double score)> Rank(List<Doc> docs, List<string> keywords, float[]? qv, UserKey key, DateOnly today, bool narrowRange)
    {
        var terms = keywords.Select(k => SearchService.ParseQuery(k.Contains(' ') ? $"\"{k}\"" : k).Include.FirstOrDefault()).OfType<SearchService.Term>().ToList();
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

    private static int PerEntryChars(int count) => count <= 4 ? 6000 : count <= 8 ? 3500 : 2500;

    private static List<(Doc doc, double score)> Fit(List<(Doc doc, double score)> ranked, int budget)
    {
        var chosen = new List<(Doc, double)>();
        var used = 0;
        foreach (var r in ranked)
        {
            if (chosen.Count >= MaxSources) break;
            var len = Math.Min(r.doc.Plain.Length, 2500) + 40;
            if (used + len > budget && chosen.Count > 0) break;
            chosen.Add(r);
            used += len;
        }
        return chosen;
    }

    private static List<(int, int)> FindAny(string folded, List<string> keywords) =>
        keywords.SelectMany(k => SearchService.ParseQuery(k).Include.SelectMany(t => SearchService.Find(folded, t))).ToList();

    [GeneratedRegex(@"\[(\d{4}(?:-\d{2}(?:-\d{2}(?:/\d{4}-\d{2}-\d{2})?)?)?)\]")] private static partial Regex Citation();
    public static HashSet<string> CitedDates(string answer) => Citation().Matches(answer).Select(m => m.Groups[1].Value).ToHashSet();

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
