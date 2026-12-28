using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>How a step went: tags sorted, tags left as they were (the AI gave no clear answer), and where the next step starts (null: done).</summary>
public record TagTidyStep(int Sorted, int Left, int? Next, int Remaining);

/// <summary>
/// Sorts the narrow topic tags the AI added before it kept to <see cref="Themes"/> into those themes. Sends only the tag
/// names. Changes only tags the AI put on entries: never the person's own, and never brings back one they removed. Works
/// in steps (<see cref="Batch"/> tags each), so a slow local model doesn't run into a time limit.
/// </summary>
public class AiTagTidier(AppDbContext db, IAiClient ai, EntryService entries, TagService tags)
{
    public const int Batch = 50;

    public static string SystemPrompt(IEnumerable<string> themes) =>
        "You file the tags of someone's private journal under broad themes. You get their tags, one per line. Reply with JSON only: " +
        "{\"themes\": {\"<tag>\": \"<theme>\"}}, with every tag copied exactly as given. The theme is one of: " +
        string.Join(", ", themes) + ". Use \"person\" for a person's name, \"place\" for a named place (a town, country, park, " +
        "venue), and \"none\" when no theme clearly fits.";

    /// <summary>The reply's answer for each tag (lower-cased); null when it can't be read.</summary>
    public static Dictionary<string, string>? Parse(string reply)
    {
        if (AiClient.ExtractJson(reply)?["themes"] is not System.Text.Json.Nodes.JsonObject o) return null;
        var map = new Dictionary<string, string>();
        foreach (var (tag, theme) in o)
            if (theme is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s))
                map[TagService.Normalize(tag).ToLowerInvariant()] = TagService.Normalize(s).ToLowerInvariant();
        return map;
    }

    public async Task<TagTidyStep> StepAsync(string userId, int after, CancellationToken ct = default)
    {
        var key = await entries.KeyAsync(userId);
        var allowed = await Themes.AllowedAsync(db, userId, key, ct);
        // Topics only the AI has used, other than the themes.
        var todo = (await db.Tags.AsNoTracking().Where(t => t.UserId == userId && t.Id > after && t.Kind == TagKind.Topic && !t.KindByUser
                && t.Entries.Any(e => e.Source == TagSource.Ai)).OrderBy(t => t.Id).ToListAsync(ct))
            .Select(t => (id: t.Id, name: key.Decrypt(t.NameEncrypted, Purpose.TagName)))
            .Where(t => !allowed.ContainsKey(t.name.ToLowerInvariant())).ToList();
        var batch = todo.Take(Batch).ToList();
        if (batch.Count == 0) return new TagTidyStep(0, 0, null, 0);

        var themes = Themes.All.Where(allowed.ContainsKey).ToList();
        var answers = Parse(await ai.ChatAsync(
            [new ChatMessage("system", SystemPrompt(themes)), new ChatMessage("user", string.Join("\n", batch.Select(t => t.name)))], json: true, ct))
            ?? throw new AiUnavailableException("The AI's reply couldn't be read.");

        var toTheme = new Dictionary<int, string?>();
        var kinds = new Dictionary<int, TagKind>();
        foreach (var (id, name) in batch)
        {
            // No answer, or one that isn't on the list: the tag stays as it is.
            if (!answers.TryGetValue(name.ToLowerInvariant(), out var a)) continue;
            if (a is "person" or "place") kinds[id] = a == "person" ? TagKind.Person : TagKind.Place;
            else if (a == "none") toTheme[id] = null;
            else if (themes.Contains(a)) toTheme[id] = a;
        }
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            try { await ApplyAsync(userId, key, toTheme, kinds, ct); }
            catch (DbUpdateException) { throw new AiUnavailableException("Your tags were changed at the same moment. Try again."); }
            await tx.CommitAsync(ct);
        }
        await tags.DeleteUnusedAsync(userId);
        var sorted = toTheme.Count + kinds.Count;
        var remaining = todo.Count - batch.Count;
        return new TagTidyStep(sorted, batch.Count - sorted, remaining > 0 ? batch[^1].id : null, remaining);
    }

    private async Task ApplyAsync(string userId, UserKey key, Dictionary<int, string?> toTheme, Dictionary<int, TagKind> kinds, CancellationToken ct)
    {
        foreach (var g in kinds.GroupBy(k => k.Value, k => k.Key))
        {
            var ids = g.ToList();
            await db.Tags.Where(t => t.UserId == userId && ids.Contains(t.Id) && !t.KindByUser && t.Kind == TagKind.Topic)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Kind, g.Key), ct);
        }
        if (toTheme.Count == 0) return;
        var old = toTheme.Keys.ToList();
        var themeTags = (await tags.GetOrCreateAsync(userId, key, toTheme.Values.OfType<string>().Distinct()))
            .Where(t => t.Kind == TagKind.Topic).ToDictionary(t => key.Decrypt(t.NameEncrypted, Purpose.TagName).ToLowerInvariant(), t => t.Id);

        // Every entry with one of these tags, trashed and private ones too (the background pass tags those as well).
        var tagged = await db.EntryTags.AsNoTracking().Where(x => x.Source == TagSource.Ai && old.Contains(x.TagId) && x.Tag.UserId == userId)
            .Select(x => new { x.EntryId, x.TagId }).ToListAsync(ct);
        var ids2 = tagged.Select(x => x.EntryId).Distinct().ToList();
        var all = (await db.EntryTags.AsNoTracking().Where(x => ids2.Contains(x.EntryId))
            .Select(x => new { x.EntryId, x.TagId, x.Source, x.Tag.Kind }).ToListAsync(ct)).ToLookup(x => x.EntryId);
        var data = await db.EntryAiData.IgnoreQueryFilters().AsNoTracking().Where(a => ids2.Contains(a.EntryId) && a.RejectedTagsEncrypted != null)
            .ToDictionaryAsync(a => a.EntryId, ct);
        foreach (var entry in tagged.GroupBy(x => x.EntryId))
        {
            var staying = all[entry.Key].Where(x => !(x.Source == TagSource.Ai && toTheme.ContainsKey(x.TagId))).ToList();
            var rejected = EntryService.RejectedTags(key, data.GetValueOrDefault(entry.Key));
            var room = Math.Min(TagService.MaxPerEntry - staying.Count,
                AiEntryProcessor.MaxTagsFromAi - staying.Count(x => x.Source == TagSource.Ai && x.Kind == TagKind.Topic));
            // The themes most of the entry's old tags belong to.
            foreach (var theme in entry.Select(x => toTheme[x.TagId]).OfType<string>().GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key))
            {
                if (room <= 0) break;
                if (rejected.Contains(theme) || !themeTags.TryGetValue(theme, out var id) || staying.Any(x => x.TagId == id)) continue;
                db.EntryTags.Add(new EntryTag { EntryId = entry.Key, TagId = id, Source = TagSource.Ai });
                room--;
            }
        }
        await db.EntryTags.Where(x => x.Source == TagSource.Ai && old.Contains(x.TagId) && x.Tag.UserId == userId).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
    }
}
