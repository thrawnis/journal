using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// People &amp; places for tags made before the AI marked them: sends only the tag names
/// (no journal text) and marks the ones the AI says are people or places. Never changes
/// a kind the person chose, or a tag already marked.
/// </summary>
public class AiTagClassifier(AppDbContext db, IAiClient ai, EntryService entries)
{
    public const int Batch = 200;

    public static string SystemPrompt =>
        "You sort the tags of someone's private journal. You get a list of their tags, one per line. Reply with JSON only: " +
        "{\"people\": string[], \"places\": string[]}. People: the tags that are a person's name. Places: the tags that are a named " +
        "place (a town, country, park, venue). Copy each tag exactly as given. Leave out everything else (topics, feelings, activities).";

    public async Task<(int people, int places)> ClassifyAsync(ApplicationUser user, CancellationToken ct = default)
    {
        var key = await entries.KeyAsync(user.Id);
        var candidates = (await db.Tags.Where(t => t.UserId == user.Id && !t.KindByUser && t.Kind == TagKind.Topic
                && t.Entries.Any(e => e.Entry.DeletedAt == null)).ToListAsync(ct))
            .Select(t => (tag: t, name: key.Decrypt(t.NameEncrypted, Purpose.TagName))).ToList();
        int people = 0, places = 0;
        foreach (var chunk in candidates.Chunk(Batch))
        {
            var reply = await ai.ChatAsync(
                [new ChatMessage("system", SystemPrompt), new ChatMessage("user", string.Join("\n", chunk.Select(c => c.name)))], json: true, ct);
            if (AiClient.ExtractJson(reply) is null) throw new AiUnavailableException("The AI's reply couldn't be read.");
            var kinds = AiEntryProcessor.ParseNames(reply, Batch, Batch);
            foreach (var (tag, name) in chunk)
                if (kinds.TryGetValue(name, out var kind))
                {
                    tag.Kind = kind;
                    if (kind == TagKind.Person) people++; else places++;
                }
        }
        await db.SaveChangesAsync(ct);
        return (people, places);
    }
}
