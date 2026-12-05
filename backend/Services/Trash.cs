using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Deleted entries wait in the Trash (<see cref="JournalEntry.DeletedAt"/>) for
/// <see cref="KeepDays"/> days, still encrypted, with their earlier versions,
/// tags and AI data, and can be restored until then.
/// </summary>
public class Trash(AppDbContext db, EntryService entries, TagService tags)
{
    public const int KeepDays = 30;

    /// <summary>The user's trashed entries (or one of them).</summary>
    public IQueryable<JournalEntry> Of(string userId) =>
        db.Entries.IgnoreQueryFilters().Where(e => e.UserId == userId && e.DeletedAt != null);

    public record RestoreResult(JournalEntry Entry, bool Merged);

    /// <summary>
    /// Puts an entry back. A day that has been written in again since is never
    /// overwritten: the restored text is added below what's there now (an earlier
    /// version is kept first), with its tags, and the trashed copy is removed.
    /// Null if there's no such entry in the user's Trash.
    /// </summary>
    public async Task<RestoreResult?> RestoreAsync(string userId, Guid id)
    {
        var e = await Of(userId).Include(x => x.Tags).FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return null;
        if (e.Precision == DatePrecision.Day
            && await db.Entries.Include(x => x.Tags).FirstOrDefaultAsync(x => x.UserId == userId && x.Precision == DatePrecision.Day && x.EntryDate == e.EntryDate) is { } live)
        {
            var key = await entries.KeyAsync(userId);
            var restored = entries.Decrypt(key, e);
            var current = entries.Decrypt(key, live);
            var text = current.Trim().Length == 0 ? restored : restored.Trim().Length == 0 ? current : current.TrimEnd() + "\n\n" + restored;
            var res = await entries.SaveAsync(userId, EntryRef.Of(live.Id), text, live.Version, "restore");
            if (res.Status == SaveStatus.Conflict) throw new InvalidOperationException("The day changed while restoring.");
            var target = await db.Entries.Include(x => x.Tags).FirstAsync(x => x.Id == live.Id);
            foreach (var t in e.Tags.Where(t => target.Tags.All(x => x.TagId != t.TagId)).Take(Math.Max(0, TagService.MaxPerEntry - target.Tags.Count)))
                target.Tags.Add(new EntryTag { EntryId = target.Id, TagId = t.TagId, Source = t.Source });
            db.Entries.Remove(e);
            await db.SaveChangesAsync();
            return new RestoreResult(target, true);
        }
        e.DeletedAt = null;
        await db.SaveChangesAsync();
        return new RestoreResult(e, false);
    }

    /// <summary>Removes trashed entries for good (one, or all of the user's). Returns how many.</summary>
    public async Task<int> DeleteForeverAsync(string userId, Guid? id = null)
    {
        var q = Of(userId);
        if (id is { } one) q = q.Where(e => e.Id == one);
        var n = await q.ExecuteDeleteAsync();   // earlier versions, AI data and tags go with them
        if (n > 0) await tags.DeleteUnusedAsync(userId);
        return n;
    }

    /// <summary>Removes, for everyone, entries that have been in the Trash longer than <see cref="KeepDays"/> days.</summary>
    public static async Task<int> PurgeAsync(AppDbContext db, DateTime utcNow, CancellationToken ct = default)
    {
        var cutoff = utcNow.AddDays(-KeepDays);
        var n = await db.Entries.IgnoreQueryFilters().Where(e => e.DeletedAt != null && e.DeletedAt < cutoff).ExecuteDeleteAsync(ct);
        if (n > 0) await db.Tags.Where(t => t.Kind != TagKind.Journal && !t.Entries.Any()).ExecuteDeleteAsync(ct);
        return n;
    }
}
