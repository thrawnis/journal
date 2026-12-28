using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Deleted entries wait in the Trash (<see cref="JournalEntry.DeletedAt"/>) for
/// <see cref="KeepDays"/> days, still encrypted, with their earlier versions,
/// tags and AI data, and can be restored until then.
/// </summary>
public class Trash(AppDbContext db, TagService tags, DayCombiner days)
{
    public const int KeepDays = 30;

    /// <summary>The user's trashed entries (or one of them).</summary>
    public IQueryable<JournalEntry> Of(string userId)
    {
        // Private journals not shown yet stay hidden here too.
        var hidden = db.HiddenJournalIds;
        return db.Entries.IgnoreQueryFilters().Where(e => e.UserId == userId && e.DeletedAt != null)
            .Where(e => hidden.Length == 0 || !e.Tags.Any(t => hidden.Contains(t.TagId)));
    }

    public record RestoreResult(JournalEntry Entry, bool Merged);

    /// <summary>
    /// Puts an entry back where it was. When its day has another entry by now, it's added to that one (<c>Merged</c>),
    /// with its photos, tags and earlier versions: nothing is overwritten.
    /// Null if there's no such entry in the user's Trash.
    /// </summary>
    public async Task<RestoreResult?> RestoreAsync(string userId, Guid id)
    {
        var e = await Of(userId).Include(x => x.Tags).Include(x => x.Photos).Include(x => x.VoiceNotes).FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return null;
        if (e.Precision == DatePrecision.Day && await days.TakenByAsync(userId, e.EntryDate, await days.JournalsOfAsync(id)) is { } there)
        {
            db.ChangeTracker.Clear();
            return await days.FoldAsync(userId, id, there.Id, "restore") is { } one ? new RestoreResult(one, true) : null;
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
