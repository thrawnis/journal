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

    public static string UserPrompt(DateOnly date, string plain, IEnumerable<string> existingTags) =>
        $"Existing tags: {string.Join(", ", existingTags.Take(150))}\n\n" +
        $"Entry for {JournalExport.LongDate(date)}:\n\"\"\"\n{(plain.Length > MaxCharsToAi ? plain[..MaxCharsToAi] + "…" : plain)}\n\"\"\"";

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

    public static string EmbeddingText(DateOnly date, string plain, string? summary) =>
        $"{JournalExport.LongDate(date)}\n{summary}\n{(plain.Length > 6000 ? plain[..6000] : plain)}";

    /// <summary>Processes one entry. Never throws for AI failures: they're recorded on the entry.</summary>
    public async Task<bool> ProcessAsync(ApplicationUser user, Guid entryId, CancellationToken ct = default)
    {
        var entry = await db.Entries.Include(e => e.Tags).FirstOrDefaultAsync(e => e.Id == entryId && e.UserId == user.Id, ct);
        if (entry is null || !user.AiEnabled || !ai.IsConfigured) return false;
        var key = await entries.KeyAsync(user.Id);
        var markdown = entries.Decrypt(key, entry);
        var hash = entry.ContentHash;
        entry.AiAttemptAt = DateTime.UtcNow;

        if (markdown.Length == 0)
        {
            entry.SummaryEncrypted = null;
            entry.EmbeddingEncrypted = null;
            foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Ai).ToList()) entry.Tags.Remove(t);
            entry.AiProcessedHash = hash;
            entry.AiProcessedAt = DateTime.UtcNow;
            entry.AiError = null;
            await db.SaveChangesAsync(ct);
            return true;
        }

        var plain = MarkdownText.ToPlainText(markdown);
        try
        {
            string? summary = key.DecryptOrNull(entry.SummaryEncrypted, Purpose.Summary);
            if (user.AiAutoSummary || user.AiAutoTags)
            {
                var names = await tags.NamesAsync(user.Id, key);
                var reply = await ai.ChatAsync(
                    [new ChatMessage("system", SystemPrompt), new ChatMessage("user", UserPrompt(entry.EntryDate, plain, names.Values.OrderBy(n => n)))],
                    json: true, ct);
                var (newSummary, newTags) = ParseReply(reply);
                if (newSummary is null && newTags.Count == 0) throw new AiUnavailableException("The AI's reply couldn't be read.");

                if (user.AiAutoSummary && newSummary is not null)
                {
                    summary = newSummary;
                    entry.SummaryEncrypted = key.Encrypt(newSummary, Purpose.Summary);
                }
                if (user.AiAutoTags) await ApplyAiTagsAsync(user.Id, key, entry, newTags);
            }
            if (user.AiSearch && ai.EmbeddingsConfigured)
            {
                var vector = (await ai.EmbedAsync([EmbeddingText(entry.EntryDate, plain, summary)], ct))[0];
                entry.EmbeddingEncrypted = key.EncryptBytes(Vectors.ToBytes(vector), Purpose.Embedding);
                entry.EmbeddingModel = ai.EmbeddingModel;
            }
            // Only mark done if the text didn't change while the AI was working.
            entry.AiProcessedHash = hash;
            entry.AiProcessedAt = DateTime.UtcNow;
            entry.AiError = null;
        }
        catch (AiUnavailableException ex)
        {
            log.LogInformation("AI processing failed for an entry: {Message}", ex.Message);
            entry.AiError = ex.Message;
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return false; }   // edited meanwhile: next pass picks it up
        await tags.DeleteUnusedAsync(user.Id);
        return entry.AiError is null;
    }

    private async Task ApplyAiTagsAsync(string userId, UserKey key, JournalEntry entry, List<string> suggested)
    {
        var rejected = EntryService.RejectedTags(key, entry);
        var allowed = suggested.Where(t => !rejected.Contains(t)).ToList();
        var wanted = await tags.GetOrCreateAsync(userId, key, allowed);
        var wantedIds = wanted.Select(t => t.Id).ToHashSet();
        foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Ai && !wantedIds.Contains(t.TagId)).ToList()) entry.Tags.Remove(t);
        foreach (var t in wanted)
            if (entry.Tags.All(x => x.TagId != t.Id) && entry.Tags.Count < TagService.MaxPerEntry)
                entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = t.Id, Source = TagSource.Ai });
    }

    /// <summary>Opt-out clean-up: removes every summary, AI tag and embedding the AI made for this user.</summary>
    public static async Task<int> DeleteAiDataAsync(AppDbContext db, string userId)
    {
        await db.EntryTags.Where(t => t.Source == TagSource.Ai && t.Entry.UserId == userId).ExecuteDeleteAsync();
        var n = await db.Entries.Where(e => e.UserId == userId).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.SummaryEncrypted, (string?)null)
            .SetProperty(e => e.EmbeddingEncrypted, (string?)null)
            .SetProperty(e => e.EmbeddingModel, (string?)null)
            .SetProperty(e => e.AiProcessedHash, (string?)null)
            .SetProperty(e => e.AiProcessedAt, (DateTime?)null)
            .SetProperty(e => e.AiAttemptAt, (DateTime?)null)
            .SetProperty(e => e.AiError, (string?)null)
            .SetProperty(e => e.AiRejectedTagsEncrypted, (string?)null));
        await db.Tags.Where(t => t.UserId == userId && !t.Entries.Any()).ExecuteDeleteAsync();
        return n;
    }
}
