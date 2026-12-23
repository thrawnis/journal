using System.Text.Json.Nodes;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// Writing prompts suggested by the AI (people who opted in): it sees the summaries of the last couple of weeks
/// (never whole entries), so the prompts can follow up on what's going on. Nothing is stored.
/// </summary>
public class AiPrompts(AppDbContext db, IAiClient ai, EntryService entries)
{
    public const int Count = 3, RecentDays = 14, MaxSummaries = 20;

    public const string SystemPrompt = """
        You suggest journaling prompts. You get short summaries of someone's recent journal entries (maybe none).
        Suggest 3 different prompts for what to write about today: short, open, kind questions (under 20 words each).
        Some may follow up on what they've written about; at least one should be general. Never repeat their words back
        as facts, never give advice, and never mention the summaries.
        Reply with JSON only: {"prompts": ["…", "…", "…"]}
        """;

    public async Task<List<string>> SuggestAsync(ApplicationUser user, DateOnly today, CancellationToken ct = default)
    {
        var key = await entries.KeyAsync(user.Id);
        var from = today.AddDays(-RecentDays);
        var recent = await db.Entries.AsNoTracking().Include(e => e.Ai)
            .Where(e => e.UserId == user.Id && e.ContentEncrypted != "" && e.PeriodEnd >= from && e.EntryDate <= today && !e.Blurred)
            .OrderByDescending(e => e.EntryDate).Take(MaxSummaries).ToListAsync(ct);
        var lines = recent.Select(e => (e.EntryDate, summary: EntryService.CurrentSummary(key, e, e.Ai)))
            .Where(x => !string.IsNullOrWhiteSpace(x.summary)).Select(x => $"{x.EntryDate:yyyy-MM-dd}: {x.summary}").ToList();
        var reply = await ai.ChatAsync(
            [new ChatMessage("system", SystemPrompt), new ChatMessage("user", lines.Count == 0 ? "(no recent entries)" : string.Join("\n", lines))], json: true, ct);
        return Parse(reply);
    }

    public static List<string> Parse(string reply)
    {
        var json = AiClient.ExtractJson(reply) ?? throw new AiUnavailableException("The AI's reply couldn't be read.");
        var list = (json["prompts"] as JsonArray ?? [])
            .Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim().Trim('"') : null)
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 300).Select(s => s!).Distinct().Take(Count).ToList();
        return list.Count > 0 ? list : throw new AiUnavailableException("The AI didn't suggest anything. Try again.");
    }
}
