using System.Text.Json.Nodes;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// Summarises an entry, suggests tags, and makes its embedding (for semantic
/// search) — only for users who have AI turned on, and only what they chose.
/// </summary>
public class AiEntryProcessor(AppDbContext db, IAiClient ai, EntryService entries, TagService tags, ILogger<AiEntryProcessor> log)
{
    public const int MaxTagsFromAi = 5;
    public const int MaxCharsToAi = 12_000;

    public static string SystemPrompt =>
        "You help someone organise their private journal. Read one day's entry and reply with JSON only: " +
        "{\"summary\": string, \"tags\": string[]}. The summary is 1–3 sentences in the second person (\"You…\"), " +
        "factual, warm, no advice, no information that isn't in the entry. Tags: up to 5 short lowercase topics " +
        "(people's first names, places, activities, feelings, themes). Prefer the person's existing tags when they fit.";

    public static string UserPrompt(DateOnly date, string plain, IEnumerable<string> existingTags) => UserPrompt(Period.Day(date), plain, existingTags);

    public static string UserPrompt(Period period, string plain, IEnumerable<string> existingTags, string? title = null) =>
        $"Existing tags: {string.Join(", ", existingTags.Take(150))}\n\n" +
        $"Entry for {(period.IsDay ? period.Label : $"sometime in {period.Label} (no exact day)")}" +
        $"{(string.IsNullOrWhiteSpace(title) ? "" : $", titled \"{title}\"")}:\n\"\"\"\n{(plain.Length > MaxCharsToAi ? plain[..MaxCharsToAi] + "…" : plain)}\n\"\"\"";

    /// <summary>Parses the model's reply into a summary and cleaned tags.</summary>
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
        return (summary, list.Take(MaxTagsFromAi).ToList());
    }

    public static string EmbeddingText(DateOnly date, string plain, string? summary) => EmbeddingText(Period.Day(date), plain, summary);

    public static string EmbeddingText(Period period, string plain, string? summary, string? title = null) =>
        $"{period.Label}{(string.IsNullOrWhiteSpace(title) ? "" : $" — {title}")}\n{summary}\n{(plain.Length > 6000 ? plain[..6000] : plain)}";

    /// <summary>
    /// Processes one entry. Never throws for AI failures: they're recorded in
    /// the entry's AI data. Writes only the AI's own table and AI-added tags,
    /// never the entry row, so it can't disturb what the person wrote.
    /// </summary>
    public async Task<bool> ProcessAsync(ApplicationUser user, Guid entryId, CancellationToken ct = default)
    {
        var entry = await db.Entries.Include(e => e.Tags).Include(e => e.Ai)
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
        var title = entry.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, entry);

        if (markdown.Length == 0)
        {
            data.SummaryEncrypted = null;
            data.EmbeddingEncrypted = null;
            data.EmbeddingModel = null;
            foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Ai).ToList()) entry.Tags.Remove(t);
            data.ProcessedHash = hash;
            data.ProcessedAt = DateTime.UtcNow;
            data.Error = null;
            return await SaveAsync(user.Id, ct);
        }

        var plain = MarkdownText.ToPlainText(markdown);
        try
        {
            string? summary = key.DecryptOrNull(data.SummaryEncrypted, Purpose.Summary);
            if (user.AiAutoSummary || user.AiAutoTags)
            {
                var names = await tags.NamesAsync(user.Id, key);
                var reply = await ai.ChatAsync(
                    [new ChatMessage("system", SystemPrompt), new ChatMessage("user", UserPrompt(Period.Of(entry), plain, names.Values.OrderBy(n => n), title))],
                    json: true, ct);
                var (newSummary, newTags) = ParseReply(reply);
                if (newSummary is null && newTags.Count == 0) throw new AiUnavailableException("The AI's reply couldn't be read.");

                if (user.AiAutoSummary && newSummary is not null)
                {
                    summary = newSummary;
                    data.SummaryEncrypted = key.Encrypt(newSummary, Purpose.Summary);
                }
                if (user.AiAutoTags) await ApplyAiTagsAsync(user.Id, key, entry, newTags);
            }
            if (user.AiSearch && ai.EmbeddingsConfigured)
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

    private async Task ApplyAiTagsAsync(string userId, UserKey key, JournalEntry entry, List<string> suggested)
    {
        var rejected = EntryService.RejectedTags(key, entry.Ai);
        var allowed = suggested.Where(t => !rejected.Contains(t)).ToList();
        var wanted = await tags.GetOrCreateAsync(userId, key, allowed);
        var wantedIds = wanted.Select(t => t.Id).ToHashSet();
        foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Ai && !wantedIds.Contains(t.TagId)).ToList()) entry.Tags.Remove(t);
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
        await db.EntryTags.Where(t => t.Source == TagSource.Ai && t.Entry.UserId == userId).ExecuteDeleteAsync();
        var n = await db.EntryAiData.Where(a => a.UserId == userId).ExecuteDeleteAsync();
        await db.Tags.Where(t => t.UserId == userId && !t.Entries.Any()).ExecuteDeleteAsync();
        return n;
    }
}
