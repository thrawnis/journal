using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Keeps every entry's journal hashtags and the journals it's filed in (<see cref="TagSource.Section"/>) in step when
/// the journals themselves change: made, renamed, merged, or made private or not. (A single save does its own, in
/// <see cref="EntryService"/>.) Trashed entries are included, so they're right if they're restored.
/// </summary>
public class SectionKeeper(AppDbContext db, EntryService entries, TagService tags)
{
    /// <summary>Reads every entry's hashtags again.</summary>
    public async Task ResyncAsync(string userId)
    {
        var key = await entries.KeyAsync(userId);
        var journals = await tags.HashtagsAsync(userId, key);
        var all = await db.Entries.IgnoreQueryFilters().AsNoTracking().Where(e => e.UserId == userId && e.ContentEncrypted != "")
            .Select(e => new { e.Id, e.ContentEncrypted }).ToListAsync();
        var filed = (await db.EntryTags.IgnoreQueryFilters().Where(t => t.Entry.UserId == userId).ToListAsync()).ToLookup(t => t.EntryId);
        foreach (var e in all)
        {
            var named = JournalSections.Named(key.Decrypt(e.ContentEncrypted, Purpose.EntryContent), journals);
            foreach (var t in filed[e.Id].Where(t => t.Source == TagSource.Section && !named.Contains(t.TagId))) db.EntryTags.Remove(t);
            foreach (var id in named.Where(id => filed[e.Id].All(t => t.TagId != id)))
                db.EntryTags.Add(new EntryTag { EntryId = e.Id, TagId = id, Source = TagSource.Section });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>How many entries (not in the Trash) have a section for this journal.</summary>
    public Task<int> CountAsync(string userId, int journalId) =>
        db.EntryTags.IgnoreQueryFilters().CountAsync(t => t.TagId == journalId && t.Source == TagSource.Section && t.Entry.UserId == userId && t.Entry.DeletedAt == null);

    /// <summary>
    /// Gives a journal's hashtags another name in every entry that has them. Call it before the journal itself is renamed
    /// or merged away, in the same transaction. Only the hashtag lines change, so summaries still fit; the version does
    /// go up, so a device with the old text open can't put the old name back without noticing.
    /// </summary>
    public async Task RenameHashtagsAsync(string userId, int journalId, string newName)
    {
        var key = await entries.KeyAsync(userId);
        var journals = await tags.HashtagsAsync(userId, key);
        if (!journals.Values.Contains(journalId)) return;
        var names = await tags.NamesAsync(userId, key);
        var list = await db.Entries.IgnoreQueryFilters().Include(e => e.Ai)
            .Where(e => e.UserId == userId && e.ContentEncrypted != "" && e.Tags.Any(t => t.TagId == journalId)).ToListAsync();
        foreach (var e in list)
        {
            var old = entries.Decrypt(key, e);
            var text = JournalSections.Rewrite(old, journals, journalId, id => id == journalId ? newName : names[id]);
            if (text == old) continue;
            var hash = EntryService.ContentHash(key, text);
            if (e.Ai is { } ai && ai.ProcessedHash == e.ContentHash) ai.ProcessedHash = hash;
            e.ContentEncrypted = key.Encrypt(text, Purpose.EntryContent);
            e.ContentHash = hash;
            e.WordCount = Formats.MarkdownText.WordCount(text);
            e.Version++;
        }
        await db.SaveChangesAsync();
    }
}
