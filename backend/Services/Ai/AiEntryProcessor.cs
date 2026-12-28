using System.Text.Json.Nodes;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// Summarizes an entry, suggests tags, and makes its embedding (for semantic
/// search) — only for users who have AI turned on, and only what they chose.
/// </summary>
public class AiEntryProcessor(AppDbContext db, IAiClient ai, EntryService entries, TagService tags, ILogger<AiEntryProcessor> log)
{
    public const int MaxTagsFromAi = 2, MaxPeopleFromAi = 5, MaxPlacesFromAi = 3;
    public const int MaxCharsToAi = 12_000;

    public static string SystemPrompt => SystemPromptFor(BlurTopics.None);

    private const string SummaryText = "The summary is 1–3 sentences " +
        "in the second person (\"You…\"), factual, warm, no advice, no information that isn't in the entry. ";

    /// <summary>What each topic covers, as the AI is told.</summary>
    public static readonly IReadOnlyList<(BlurTopics Topic, string Name, string Covers)> BlurTopicText =
    [
        (BlurTopics.Health, "health", "health and medical matters: conditions, symptoms, injuries, medication, treatment, tests, appointments"),
        (BlurTopics.Sexual, "sexual", "sex and intimacy: sexual activity, desires and preferences, intimate details about partners"),
        (BlurTopics.Mental, "mental", "mental health: therapy, diagnoses, crises, self-harm, panic, deep distress"),
        (BlurTopics.Other, "other", "money troubles, legal matters, alcohol or drug use, and other people's secrets"),
    ];

    /// <summary>The instructions; with topics, it also asks which passages the person might want blurred on screen.</summary>
    public static string SystemPromptFor(BlurTopics blur)
    {
        var topics = BlurTopicText.Where(t => blur.HasFlag(t.Topic)).ToList();
        var blurShape = topics.Count == 0 ? "" : ", \"blur\": {\"whole\": boolean, \"parts\": [{\"quote\": string, \"topic\": string}]}";
        var blurText = topics.Count == 0 ? "" :
            " Blur: the writer wants help spotting passages they'd rather not have seen at a glance on their screen, about " +
            string.Join("; ", topics.Select(t => $"\"{t.Name}\" ({t.Covers})")) + ". For each such passage, give \"quote\": " +
            "the exact words from the entry, copied character for character (a sentence or a few; no \"…\", never reworded), " +
            "and its \"topic\" (one of " + string.Join(", ", topics.Select(t => $"\"{t.Name}\"")) + "). Skip text already " +
            "between || marks (it's blurred already). Set \"whole\" to true only when most of the entry is about these topics. " +
            "Don't judge, warn or comment. Use {\"whole\": false, \"parts\": []} when there's nothing.";
        return "You help someone organize their private journal. Read one day's entry and reply with JSON only: " +
        "{\"summary\": string, \"tags\": string[], \"people\": string[], \"places\": string[]" + blurShape + "}. " + SummaryText + "Tags: the one or two broad " +
        "themes the entry is mostly about, chosen only from the list of themes given with it and copied exactly; [] when none clearly " +
        "fits. Don't make up tags, and leave out anything mentioned only in passing. People: up to 5 people the writer mentions by name, as they're named " +
        "(first names are fine; not the writer, not \"mum\" or \"my boss\" unless that's how they're always called). Places: " +
        "up to 3 named places (towns, countries, parks, venues; not \"home\" or \"work\"). Use [] when there are none. " +
        "Name people and places as in the list of known ones when they're the same." + blurText;
    }

    /// <summary>The instructions when only the tags are made again (quicker, and the summary stays as it is).</summary>
    public static string TagsPrompt =>
        SystemPrompt.Replace("{\"summary\": string, \"tags\"", "{\"tags\"").Replace(SummaryText, "");

    /// <summary>The passages the reply suggests blurring (not yet checked against the text: see <see cref="Blur.Clean"/>).</summary>
    public static BlurSuggestion ParseBlur(string reply)
    {
        var json = AiClient.ExtractJson(reply);
        if (json?["blur"] is not JsonObject blur) return new BlurSuggestion(false, []);
        var whole = blur["whole"] is JsonValue w && w.TryGetValue<bool>(out var b) && b;
        var parts = new List<BlurPart>();
        if (blur["parts"] is JsonArray arr)
            foreach (var p in arr)
                if (p is JsonObject o && o["quote"] is JsonValue q && q.TryGetValue<string>(out var quote)
                    && o["topic"] is JsonValue t && t.TryGetValue<string>(out var topic))
                    parts.Add(new BlurPart(quote, topic));
        return new BlurSuggestion(whole, parts);
    }

    public static string UserPrompt(DateOnly date, string plain, IEnumerable<string> themes) => UserPrompt(Period.Day(date), plain, themes, []);

    public static string UserPrompt(Period period, string plain, IEnumerable<string> themes, IEnumerable<string> known, string? title = null) =>
        $"Themes: {string.Join(", ", themes.Take(150))}\nKnown people and places: {string.Join(", ", known.Take(150))}\n\n" +
        $"Entry for {(period.IsDay ? period.Label : period.Precision == DatePrecision.Range ? $"{period.Label} (a range of days)" : $"sometime in {period.Label} (no exact day)")}" +
        $"{(string.IsNullOrWhiteSpace(title) ? "" : $", titled \"{title}\"")}:\n\"\"\"\n{(plain.Length > MaxCharsToAi ? plain[..MaxCharsToAi] + "…" : plain)}\n\"\"\"";

    /// <summary>Parses the model's reply into a summary and cleaned tags (not yet held to <see cref="Themes"/>).</summary>
    public static (string? summary, List<string> tags) ParseReply(string reply)
    {
        var json = AiClient.ExtractJson(reply);
        if (json is null) return (null, []);
        string? summary = null;
        if (json["summary"] is JsonValue sv && sv.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
            summary = s.Trim().Length > 1000 ? s.Trim()[..1000] : s.Trim();
        var list = new List<string>();
        if (json["tags"] is JsonArray arr)
            foreach (var t in arr)
                if (t is JsonValue v && v.TryGetValue<string>(out var name))
                {
                    var n = TagService.Normalize(name);
                    if (n.Length > 0 && n.Length <= 30 && !list.Contains(n, StringComparer.OrdinalIgnoreCase)) list.Add(n);
                }
        return (summary, list);
    }

    /// <summary>The people and places in the model's reply (cleaned like tags); a name in both counts as a person.</summary>
    public static Dictionary<string, TagKind> ParseNames(string reply, int maxPeople = MaxPeopleFromAi, int maxPlaces = MaxPlacesFromAi)
    {
        var json = AiClient.ExtractJson(reply);
        var found = new Dictionary<string, TagKind>(StringComparer.OrdinalIgnoreCase);
        if (json is null) return found;
        void Read(string field, TagKind kind, int max)
        {
            if (json[field] is not JsonArray arr) return;
            var n = 0;
            foreach (var t in arr)
                if (n < max && t is JsonValue v && v.TryGetValue<string>(out var name))
                {
                    var clean = TagService.Normalize(name);
                    if (clean.Length == 0 || clean.Length > 30 || found.ContainsKey(clean)) continue;
                    found[clean] = kind;
                    n++;
                }
        }
        Read("people", TagKind.Person, maxPeople);
        Read("places", TagKind.Place, maxPlaces);
        return found;
    }

    public static string EmbeddingText(DateOnly date, string plain, string? summary) => EmbeddingText(Period.Day(date), plain, summary);

    public static string EmbeddingText(Period period, string plain, string? summary, string? title = null) =>
        $"{period.Label}{(string.IsNullOrWhiteSpace(title) ? "" : $" — {title}")}\n{summary}\n{(plain.Length > 6000 ? plain[..6000] : plain)}";

    /// <summary>
    /// Processes one entry. Never throws for AI failures: they're recorded in
    /// the entry's AI data. Writes only the AI's own table and AI-added tags,
    /// never the entry row, so it can't disturb what the person wrote.
    /// In the <paramref name="background"/>, an entry that's up to date except for its tags (<see cref="EntryAiData.Retag"/>)
    /// gets only those made again.
    /// </summary>
    public async Task<bool> ProcessAsync(ApplicationUser user, Guid entryId, CancellationToken ct = default, bool background = false)
    {
        var entry = await db.Entries.Include(e => e.Tags).ThenInclude(t => t.Tag).Include(e => e.Ai)
            .FirstOrDefaultAsync(e => e.Id == entryId && e.UserId == user.Id, ct);
        if (entry is null || !user.AiEnabled || !ai.IsConfigured) return false;
        var key = await entries.KeyAsync(user.Id);
        var markdown = entries.Decrypt(key, entry);
        var hash = entry.ContentHash;
        var data = EntryService.AiDataFor(entry);
        data.AttemptAt = DateTime.UtcNow;
        // A summary of an earlier version never survives: it's replaced below, or left out if
        // summaries are off or the AI gives none.
        if (data.ProcessedHash != hash) data.SummaryEncrypted = null;
        var tagsOnly = background && data.Retag && data.ProcessedHash == hash;
        var title = entry.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, entry);

        if (data.ProcessedHash != hash) data.BlurSuggestionEncrypted = null;
        var blurTopics = !tagsOnly && user.AiBlurSuggest ? (BlurTopics)user.AiBlurTopics & BlurTopics.All : BlurTopics.None;

        // What the AI is given: the writing without journal hashtags (journals are the person's own filing, and their names stay here).
        var writing = JournalSections.WithoutHashtags(markdown, await tags.HashtagsAsync(user.Id, key));
        if (writing.Trim().Length == 0)
        {
            data.SummaryEncrypted = null;
            data.BlurSuggestionEncrypted = null;
            data.EmbeddingEncrypted = null;
            data.EmbeddingModel = null;
            foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Ai && t.Tag.Kind != TagKind.Journal).ToList()) entry.Tags.Remove(t);
            data.Retag = false;
            data.ProcessedHash = hash;
            data.ProcessedAt = DateTime.UtcNow;
            data.Error = null;
            return await SaveAsync(user.Id, ct);
        }

        var plain = MarkdownText.ToPlainText(writing);
        try
        {
            string? summary = key.DecryptOrNull(data.SummaryEncrypted, Purpose.Summary);
            if (user.AiAutoSummary || user.AiAutoTags || blurTopics != BlurTopics.None)
            {
                // The AI picks from broad themes and the person's own tags; journals are the person's own filing.
                var themes = await Themes.AllowedAsync(db, user.Id, key, ct);
                var known = (await db.Tags.AsNoTracking().Where(t => t.UserId == user.Id && (t.Kind == TagKind.Person || t.Kind == TagKind.Place))
                    .Select(t => t.NameEncrypted).ToListAsync(ct)).Select(n => key.Decrypt(n, Purpose.TagName)).OrderBy(n => n);
                var reply = await ai.ChatAsync(
                    [new ChatMessage("system", tagsOnly ? TagsPrompt : SystemPromptFor(blurTopics)), new ChatMessage("user", UserPrompt(Period.Of(entry), plain, themes.Values, known, title))],
                    json: true, ct);
                var (newSummary, newTags) = ParseReply(reply);
                var names = ParseNames(reply);
                // No theme fitting is an answer too, so only a reply without anything asked for is unreadable.
                if (newSummary is null && AiClient.ExtractJson(reply) is var json && json?["tags"] is null && json?["blur"] is null)
                    throw new AiUnavailableException("The AI's reply couldn't be read.");
                newTags = [.. names.Keys, .. newTags.Where(t => !names.ContainsKey(t)).Select(t => themes.GetValueOrDefault(t.ToLowerInvariant())).OfType<string>().Take(MaxTagsFromAi)];
                // What to blur is only ever suggested: nothing changes until the person says yes.
                if (!tagsOnly) data.BlurSuggestionEncrypted = blurTopics == BlurTopics.None || entry.Blurred ? null
                    : Blur.Seal(key, Blur.Clean(markdown, ParseBlur(reply), blurTopics, Blur.Rejected(key, data)));

                if (!tagsOnly && user.AiAutoSummary && newSummary is not null)
                {
                    summary = newSummary;
                    data.SummaryEncrypted = key.Encrypt(newSummary, Purpose.Summary);
                }
                if (user.AiAutoTags)
                {
                    await ApplyAiTagsAsync(user.Id, key, entry, newTags, names);
                    data.Retag = false;
                }
            }
            if (!tagsOnly && user.AiSearch && ai.EmbeddingsConfigured)
            {
                var vector = (await ai.EmbedAsync([EmbeddingText(Period.Of(entry), plain, summary, title)], ct))[0];
                data.EmbeddingEncrypted = key.EncryptBytes(Vectors.ToBytes(vector), Purpose.Embedding);
                data.EmbeddingModel = ai.EmbeddingModel;
            }
            // Made from the text as it was when this started: if the person
            // edits meanwhile, the hashes differ and the next pass redoes it.
            data.ProcessedHash = hash;
            data.ProcessedAt = DateTime.UtcNow;
            data.Error = null;
        }
        catch (AiUnavailableException ex)
        {
            log.LogInformation("AI processing failed for an entry: {Message}", ex.Message);
            data.Error = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
        }
        var error = data.Error;
        return await SaveAsync(user.Id, ct) && error is null;
    }

    private async Task<bool> SaveAsync(string userId, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // The day was deleted (or its tags changed) meanwhile: the next pass sorts it out.
            db.ChangeTracker.Clear();
            return false;
        }
        await tags.DeleteUnusedAsync(userId);
        return true;
    }

    private async Task ApplyAiTagsAsync(string userId, UserKey key, JournalEntry entry, List<string> suggested, Dictionary<string, TagKind> kinds)
    {
        var rejected = EntryService.RejectedTags(key, entry.Ai);
        var allowed = suggested.Where(t => !rejected.Contains(t)).ToList();
        // The AI never puts an entry in a journal, even if it suggests a journal's name.
        var wanted = (await tags.GetOrCreateAsync(userId, key, allowed)).Where(t => t.Kind != TagKind.Journal).ToList();
        var wantedIds = wanted.Select(t => t.Id).ToHashSet();
        // People and places: the AI marks a tag once; it never changes what the person chose, or one already marked.
        foreach (var t in wanted.Where(t => !t.KindByUser && t.Kind == TagKind.Topic))
            if (kinds.TryGetValue(key.Decrypt(t.NameEncrypted, Purpose.TagName), out var kind)) t.Kind = kind;
        foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Ai && t.Tag?.Kind != TagKind.Journal && !wantedIds.Contains(t.TagId)).ToList()) entry.Tags.Remove(t);
        foreach (var t in wanted)
            if (entry.Tags.All(x => x.TagId != t.Id) && entry.Tags.Count < TagService.MaxPerEntry)
                entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = t.Id, Source = TagSource.Ai });
    }

    /// <summary>
    /// Opt-out clean-up: removes everything the AI made for this user (every
    /// summary, search fingerprint and AI-added tag, and the list of tags they
    /// turned down). Their own writing and tags are untouched.
    /// </summary>
    public static async Task<int> DeleteAiDataAsync(AppDbContext db, string userId)
    {
        await DeleteAiTagsAsync(db, userId);
        var n = await db.EntryAiData.Where(a => a.UserId == userId).ExecuteDeleteAsync();
        return n;
    }

    /// <summary>
    /// Removes every tag the AI added (topics, people and places) from every entry, and with <paramref name="imported"/>
    /// the ones that came with imports. The person's own tags, and journals, are untouched. <paramref name="keepMarked"/> leaves
    /// tags whose kind the person chose (a person, a place or neither), so that choice isn't lost before entries are tagged again.
    /// </summary>
    public static async Task DeleteAiTagsAsync(AppDbContext db, string userId, bool imported = false, bool keepMarked = false)
    {
        await db.EntryTags.Where(t => (t.Source == TagSource.Ai || (imported && t.Source == TagSource.Import))
            && t.Tag.UserId == userId && t.Tag.Kind != TagKind.Journal && !(keepMarked && t.Tag.KindByUser)).ExecuteDeleteAsync();
        await db.Tags.Where(t => t.UserId == userId && !t.KindByUser && (t.Kind == TagKind.Person || t.Kind == TagKind.Place))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Kind, TagKind.Topic));
        await db.Tags.Where(t => t.UserId == userId && t.Kind != TagKind.Journal && !t.Entries.Any()).ExecuteDeleteAsync();
    }
}
