using System.Text.Json;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public record CombineEntry(Guid Id, int Version, int Words, List<TagDto> Journals);
/// <summary>A day that can become one entry: what it has now, and the text it would have. <c>Problem</c> says why it can't be combined.</summary>
public record CombineDay(string Date, List<CombineEntry> Entries, string Content, bool Blurred, int Photos, int VoiceNotes, string? Problem);
public record CombineItem(Guid Id, int Version);
public record CombineDayRequest(string Date, List<CombineItem> Entries);
public record CombinedDay(string Date, Guid Id, List<Guid> From);
public record SkippedDay(string Date, string Reason);

/// <summary>
/// Makes one entry of a day's separate ones, each journal's writing under its hashtag (<see cref="JournalSections"/>).
/// The combined entry is new, with copies of the photos and voice notes; the separate ones go to the Trash untouched, so
/// it can be undone. Entries in private journals are never combined (their writing would no longer be hidden), nor are
/// range, month and year entries.
/// </summary>
public class DayCombiner(AppDbContext db, EntryService entries, TagService tags)
{
    /// <summary>What a day's entries become together. <c>Ticked</c>: journals the whole entry goes in.</summary>
    public record Plan(string Content, List<int> Ticked, string? Problem);

    /// <summary>
    /// Writing in no journal comes first, then each journal's in the order they first appear; writing is only moved, never
    /// changed or dropped. When it all belongs to the same journals, no hashtags are needed.
    /// </summary>
    public static Plan Compose(IReadOnlyList<(IReadOnlyList<int> Ticked, string Text)> day, IReadOnlyDictionary<string, int> journals, Func<int, string> name)
    {
        var groups = new List<(List<int> ids, List<string> texts)>();
        foreach (var (ticked, text) in day)
            foreach (var s in JournalSections.Split(text, journals))
            {
                if (s.Text.Trim().Length == 0) continue;
                var ids = s.Journals.Count > 0 ? s.Journals : ticked;
                var at = groups.FindIndex(g => g.ids.ToHashSet().SetEquals(ids));
                if (at < 0) { groups.Add((ids.ToList(), [])); at = groups.Count - 1; }
                groups[at].texts.Add(JournalSections.Closed(s.Text));
            }
        // Journals with nothing written in them that day (only photos, say) keep a hashtag of their own at the end.
        var all = day.SelectMany(e => e.Ticked.Concat(JournalSections.Split(e.Text, journals).SelectMany(s => s.Journals))).Distinct().ToList();
        if (groups.Count == 0) return new Plan("", all, null);
        var bare = all.Where(id => groups.All(g => !g.ids.Contains(id))).ToList();
        if (groups.Count == 1 && bare.Count == 0) return new Plan(EntryService.Normalize(string.Join("\n\n", groups[0].texts)), groups[0].ids, null);

        if (all.Select(name).FirstOrDefault(n => !JournalSections.CanMark(n)) is { } odd)
            return new Plan("", [], $"The journal \"{odd}\" can't be written as a hashtag. Rename it first.");
        var parts = groups.OrderBy(g => g.ids.Count == 0 ? 0 : 1).Select(g =>
            (g.ids.Count == 0 ? "" : JournalSections.Line(g.ids.Select(name)) + "\n\n") + string.Join("\n\n", g.texts))
            .Concat(bare.Select(id => JournalSections.Line([name(id)])));
        return new Plan(EntryService.Normalize(string.Join("\n\n", parts)), [], null);
    }

    private record Context(UserKey Key, Dictionary<string, int> Journals, TagNames Names, int[] Private);

    private async Task<Context> ContextAsync(string userId)
    {
        var key = await entries.KeyAsync(userId);
        return new Context(key, await tags.HashtagsAsync(userId, key), await tags.NamesAsync(userId, key),
            await db.Tags.Where(t => t.UserId == userId && t.Kind == TagKind.Journal && t.Private).Select(t => t.Id).ToArrayAsync());
    }

    /// <summary>The day entries that can be combined, oldest first within a day.</summary>
    private IQueryable<JournalEntry> Candidates(string userId, int[] privateIds) =>
        db.Entries.Where(e => e.UserId == userId && e.Precision == DatePrecision.Day && !e.Tags.Any(t => privateIds.Contains(t.TagId)))
            .OrderBy(e => e.EntryDate).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id);

    private Plan PlanFor(Context c, List<JournalEntry> day)
    {
        var plan = Compose(day.Select(e => ((IReadOnlyList<int>)Ticked(c, e), entries.Decrypt(c.Key, e))).ToList(), c.Journals, id => c.Names[id]);
        return plan.Problem is null && plan.Content.Length > EntryService.MaxContentChars ? plan with { Problem = "Together they're too long for one entry." } : plan;
    }

    private static List<int> Ticked(Context c, JournalEntry e) =>
        e.Tags.Where(t => t.Source != TagSource.Section && c.Names.Journals.ContainsKey(t.TagId)).Select(t => t.TagId).OrderBy(id => c.Names[id], StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every day with more than one entry, newest first, and what it would become. Changes nothing.</summary>
    public async Task<List<CombineDay>> PreviewAsync(string userId)
    {
        var c = await ContextAsync(userId);
        var several = await Candidates(userId, c.Private).GroupBy(e => e.EntryDate).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync();
        var list = await Candidates(userId, c.Private).AsNoTracking().Include(e => e.Tags).Include(e => e.Photos).Include(e => e.VoiceNotes)
            .Where(e => several.Contains(e.EntryDate)).AsSplitQuery().ToListAsync();
        return list.GroupBy(e => e.EntryDate).OrderByDescending(g => g.Key).Select(g =>
        {
            var day = g.ToList();
            var plan = PlanFor(c, day);
            return new CombineDay(g.Key.ToString("yyyy-MM-dd"),
                day.Select(e => new CombineEntry(e.Id, e.Version, e.WordCount, EntryService.TagDtos(e.Tags, c.Names).Where(t => t.Journal).ToList())).ToList(),
                plan.Content, day.Any(e => e.Blurred), day.Sum(e => e.Photos.Count), day.Sum(e => e.VoiceNotes.Count), plan.Problem);
        }).ToList();
    }

    /// <summary>Combines a day, if its entries are still the ones (and versions) that were shown.</summary>
    public async Task<(CombinedDay? done, SkippedDay? skipped)> CombineAsync(string userId, DateOnly date, IReadOnlyCollection<CombineItem> expected)
    {
        var text = date.ToString("yyyy-MM-dd");
        db.ChangeTracker.Clear();
        var c = await ContextAsync(userId);
        var day = await Candidates(userId, c.Private).Include(e => e.Tags).Include(e => e.Ai).Where(e => e.EntryDate == date).ToListAsync();
        if (day.Count < 2 || !day.Select(e => (e.Id, e.Version)).ToHashSet().SetEquals(expected.Select(x => (x.Id, x.Version))))
            return (null, new SkippedDay(text, "This day changed since it was shown."));
        var plan = PlanFor(c, day);
        if (plan.Problem is { } why) return (null, new SkippedDay(text, why));

        var now = DateTime.UtcNow;
        var one = new JournalEntry
        {
            UserId = userId, EntryDate = date,
            ContentEncrypted = plan.Content.Length == 0 ? "" : c.Key.Encrypt(plan.Content, Purpose.EntryContent),
            ContentHash = EntryService.ContentHash(c.Key, plan.Content), WordCount = Formats.MarkdownText.WordCount(plan.Content),
            // Dated like the writing in it, so reminders and "edited" times don't take it for new writing.
            CreatedAt = day.Min(e => e.CreatedAt), UpdatedAt = day.Max(e => e.UpdatedAt),
            Starred = day.Any(e => e.Starred), Blurred = day.Any(e => e.Blurred),
        };
        foreach (var id in plan.Ticked) one.Tags.Add(new EntryTag { EntryId = one.Id, TagId = id, Source = TagSource.User });
        foreach (var id in JournalSections.Named(plan.Content, c.Journals).Where(id => !plan.Ticked.Contains(id)))
            one.Tags.Add(new EntryTag { EntryId = one.Id, TagId = id, Source = TagSource.Section });
        // Its other tags: all of theirs. One the person added anywhere stays theirs (the AI doesn't take it off again).
        foreach (var g in day.SelectMany(e => e.Tags).Where(t => !c.Names.Journals.ContainsKey(t.TagId)).GroupBy(t => t.TagId))
            one.Tags.Add(new EntryTag { EntryId = one.Id, TagId = g.Key, Source = g.Any(t => t.Source != TagSource.Ai) ? TagSource.User : TagSource.Ai });
        // What the person said no to (tags, blurring) isn't suggested again.
        var noTags = day.SelectMany(e => EntryService.RejectedTags(c.Key, e.Ai)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var noBlur = day.SelectMany(e => Blur.Rejected(c.Key, e.Ai)).Where(q => q != Blur.WholeKey).Distinct().ToList();
        if (noTags.Count + noBlur.Count > 0)
            one.Ai = new EntryAiData
            {
                EntryId = one.Id, UserId = userId,
                RejectedTagsEncrypted = noTags.Count == 0 ? null : c.Key.Encrypt(JsonSerializer.Serialize(noTags.Take(200)), Purpose.RejectedTags),
                BlurRejectedEncrypted = noBlur.Count == 0 ? null : Blur.SealRejected(c.Key, noBlur),
            };

        // Copies of the photos and voice notes (still encrypted), in the same order: the originals stay with the trashed entries.
        var ids = day.Select(e => e.Id).ToList();
        var photos = await db.EntryPhotos.AsNoTracking().Include(p => p.Data).Where(p => ids.Contains(p.EntryId)).ToListAsync();
        var position = 0;
        foreach (var p in photos.OrderBy(p => ids.IndexOf(p.EntryId)).ThenBy(p => p.Position).DistinctBy(p => p.Hash.Length > 0 ? p.Hash : p.Id.ToString()))
            one.Photos.Add(new EntryPhoto
            {
                EntryId = one.Id, UserId = userId, Position = position++, ContentType = p.ContentType, Width = p.Width, Height = p.Height,
                Bytes = p.Bytes, Hash = p.Hash, CreatedAt = p.CreatedAt,
                Data = new EntryPhotoData { ImageEncrypted = p.Data.ImageEncrypted, ThumbEncrypted = p.Data.ThumbEncrypted },
            });
        var voice = await db.EntryVoiceNotes.AsNoTracking().Include(v => v.Data).Where(v => ids.Contains(v.EntryId)).ToListAsync();
        foreach (var v in voice.OrderBy(v => v.CreatedAt).DistinctBy(v => v.Hash.Length > 0 ? v.Hash : v.Id.ToString()))
            one.VoiceNotes.Add(new EntryVoiceNote
            {
                EntryId = one.Id, UserId = userId, ContentType = v.ContentType, Seconds = v.Seconds, Bytes = v.Bytes, Hash = v.Hash, CreatedAt = v.CreatedAt,
                Data = new EntryVoiceNoteData { AudioEncrypted = v.Data.AudioEncrypted },
            });

        db.Entries.Add(one);
        // Saved together, or not at all: an entry saved elsewhere in the meantime (its version moved on) stops it.
        foreach (var e in day) e.DeletedAt = now;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return (null, new SkippedDay(text, "This day changed since it was shown.")); }
        finally { db.ChangeTracker.Clear(); }
        return (new CombinedDay(text, one.Id, ids), null);
    }

    /// <summary>Takes a day apart again: its separate entries come back from the Trash, and the combined one goes there. False if any of them is gone.</summary>
    public async Task<bool> UndoAsync(string userId, Guid id, IReadOnlyCollection<Guid> from)
    {
        var one = await db.Entries.FirstOrDefaultAsync(e => e.UserId == userId && e.Id == id);
        var old = await db.Entries.IgnoreQueryFilters().Where(e => e.UserId == userId && e.DeletedAt != null && from.Contains(e.Id)).ToListAsync();
        if (one is null || old.Count == 0 || old.Count != from.Distinct().Count() || old.Any(e => e.EntryDate != one.EntryDate)) return false;
        foreach (var e in old) e.DeletedAt = null;
        one.DeletedAt = DateTime.UtcNow;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return false; }
        finally { db.ChangeTracker.Clear(); }
        return true;
    }
}
