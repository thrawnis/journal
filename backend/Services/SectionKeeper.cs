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
            foreach (var t in filed[e.Id].Where(t => named.Contains(t.TagId))) t.Source = TagSource.Section;
            foreach (var id in named.Where(id => filed[e.Id].All(t => t.TagId != id)))
                db.EntryTags.Add(new EntryTag { EntryId = e.Id, TagId = id, Source = TagSource.Section });
        }
        await db.SaveChangesAsync();
        await WriteTickedAsync(userId);
    }

    /// <summary>
    /// Gives every entry still filed by a tick the journal's hashtag instead (entries from before hashtags were the only way, a tag
    /// that became a journal, a journal no longer private). Private journals stay ticked. Returns how many entries changed.
    /// </summary>
    public async Task<int> WriteTickedAsync(string userId)
    {
        var key = await entries.KeyAsync(userId);
        var journals = await tags.HashtagsAsync(userId, key);
        if (journals.Count == 0) return 0;
        var names = await tags.NamesAsync(userId, key);
        var ids = journals.Values.Where(id => JournalSections.CanMark(names[id])).ToList();
        var standard = await entries.DefaultJournalAsync(userId);
        var todo = await db.EntryTags.IgnoreQueryFilters().Where(t => ids.Contains(t.TagId) && t.Source != TagSource.Section && t.Entry.UserId == userId)
            .Select(t => t.EntryId).Distinct().ToListAsync();
        foreach (var some in todo.Chunk(100))
        {
            db.ChangeTracker.Clear();
            var list = await db.Entries.IgnoreQueryFilters().Include(e => e.Tags).Include(e => e.Ai).Where(e => some.Contains(e.Id)).AsSplitQuery().ToListAsync();
            var media = (await db.EntryPhotos.Where(p => some.Contains(p.EntryId)).Select(p => p.EntryId)
                .Union(db.EntryVoiceNotes.Where(v => some.Contains(v.EntryId)).Select(v => v.EntryId)).ToListAsync()).ToHashSet();
            foreach (var e in list)
            {
                // A day nothing was written on, in the default journal only because new entries were: it starts with the hashtag once
                // written in. (With the hashtag now, it would count as written.)
                if (e.ContentEncrypted.Length == 0 && e.Precision == DatePrecision.Day && !media.Contains(e.Id))
                    foreach (var t in e.Tags.Where(t => t.TagId == standard && t.Source != TagSource.Section).ToList()) e.Tags.Remove(t);
                await entries.WriteHashtagsAsync(key, e, journals, id => names[id]);
            }
            await db.SaveChangesAsync();
        }
        db.ChangeTracker.Clear();
        return todo.Count;
    }

    /// <summary>
    /// Before a journal becomes private (or part of a private one): its entries are ticked in it instead of having its hashtag, since
    /// it hides whole entries. Returns how many entries it can't be done for, as only a part is in the journal; then nothing changes.
    /// </summary>
    public async Task<int> TickWholeAsync(string userId, int journalId)
    {
        var key = await entries.KeyAsync(userId);
        var journals = await tags.HashtagsAsync(userId, key);
        var names = await tags.NamesAsync(userId, key);
        var list = await db.Entries.IgnoreQueryFilters().Include(e => e.Tags).Include(e => e.Ai)
            .Where(e => e.UserId == userId && e.Tags.Any(t => t.TagId == journalId && t.Source == TagSource.Section)).AsSplitQuery().ToListAsync();
        var next = list.Select(e => (e, old: entries.Decrypt(key, e))).Select(x => (x.e, x.old, text: JournalSections.Unfile(x.old, journals, journalId, id => names[id]))).ToList();
        if (next.Count(x => x.text is null && x.e.DeletedAt == null) is > 0 and var mixed) return mixed;
        foreach (var (e, old, text) in next)
        {
            if (text is not null) await entries.RetextAsync(key, e, old, EntryService.Normalize(text));
            // (In the Trash, an entry only partly in it is hidden whole too.)
            e.Tags.First(t => t.TagId == journalId).Source = TagSource.User;
        }
        await db.SaveChangesAsync();
        return 0;
    }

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
            await entries.RetextAsync(key, e, old, text);
        }
        await db.SaveChangesAsync();
    }
}

/// <summary>At startup: entries filed by ticking a journal (from before hashtags were the only way) get its hashtag. Does nothing once done.</summary>
public static class JournalHashtagUpgrade
{
    public static async Task RunAsync(IServiceProvider services, ILogger log)
    {
        List<string> users;
        using (var scope = services.CreateScope())
            users = await scope.ServiceProvider.GetRequiredService<AppDbContext>().EntryTags.IgnoreQueryFilters()
                .Where(t => t.Source != TagSource.Section && t.Tag.Kind == TagKind.Journal && !t.Tag.Private).Select(t => t.Entry.UserId).Distinct().ToListAsync();
        foreach (var userId in users)
        {
            using var scope = services.CreateScope();
            try
            {
                var n = await scope.ServiceProvider.GetRequiredService<SectionKeeper>().WriteTickedAsync(userId);
                if (n > 0) log.LogInformation("Journal hashtags written into {Count} entries that were filed by ticking a journal.", n);
            }
            // Those entries stay ticked, and in their journals; tried again at the next start.
            catch (Exception ex) { log.LogError(ex, "Journal hashtags couldn't be written for an account."); }
        }
    }
}
