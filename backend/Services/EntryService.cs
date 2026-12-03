using System.Text.Json;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public enum SaveStatus { Saved, Unchanged, Conflict }
public record SaveResult(SaveStatus Status, JournalEntry? Entry);

/// <summary>
/// Reading and writing entries. Saves are optimistic: each names the version
/// it edited, so two devices editing the same day never silently overwrite
/// each other. Earlier text is kept as revisions (at most every few minutes,
/// and always before a large deletion), so mistakes can be undone.
/// </summary>
public class EntryService(AppDbContext db, EncryptionService encryption, TagService tags)
{
    public const int MaxContentChars = 1_000_000;
    public const int MaxRevisionsPerEntry = 50;
    public static readonly TimeSpan RevisionInterval = TimeSpan.FromMinutes(10);
    public static readonly DateOnly MinDate = new(1800, 1, 1), MaxDate = new(2299, 12, 31);

    private readonly Dictionary<string, UserKey> _keys = [];

    public async Task<UserKey> KeyAsync(string userId)
    {
        if (_keys.TryGetValue(userId, out var k)) return k;
        var wrapped = await db.Users.Where(u => u.Id == userId).Select(u => u.EncryptedDataKey).FirstAsync();
        return _keys[userId] = encryption.Open(wrapped);
    }

    public static string Normalize(string? content)
    {
        var s = (content ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        s = string.Join("\n", s.Split('\n').Select(l => l.TrimEnd(' ', '\t').Length == 0 ? "" : l)).Trim('\n');
        // Lines that are only whitespace are blank; an entry that's only whitespace is empty.
        return s.Trim().Length == 0 ? "" : s + "\n";
    }

    public static string ContentHash(UserKey key, string content) => key.Hash("content:" + content);

    public string Decrypt(UserKey key, JournalEntry e) =>
        e.ContentEncrypted.Length == 0 ? "" : key.Decrypt(e.ContentEncrypted, Purpose.EntryContent);

    public async Task<EntryDto> ToDtoAsync(UserKey key, JournalEntry e, Dictionary<int, string>? tagNames = null)
    {
        tagNames ??= await tags.NamesAsync(e.UserId, key);
        var entryTags = await db.EntryTags.AsNoTracking().Where(t => t.EntryId == e.Id).ToListAsync();
        return ToDto(key, e, entryTags, tagNames, await AiDataAsync(e.Id));
    }

    /// <summary>The AI's data for an entry (its own table), or null.</summary>
    public Task<EntryAiData?> AiDataAsync(Guid entryId) =>
        db.EntryAiData.AsNoTracking().FirstOrDefaultAsync(a => a.EntryId == entryId);

    /// <summary>The day as the app shows it. <paramref name="ai"/> is the entry's AI data (pass it explicitly so it's never left out by accident).</summary>
    public EntryDto ToDto(UserKey key, JournalEntry e, IEnumerable<EntryTag> entryTags, Dictionary<int, string> tagNames, EntryAiData? ai) => new(
        e.Id, e.EntryDate.ToString("yyyy-MM-dd"), Decrypt(key, e), e.Version, e.WordCount, e.CreatedAt, e.UpdatedAt,
        entryTags.Where(t => tagNames.ContainsKey(t.TagId))
            .Select(t => new TagDto(t.TagId, tagNames[t.TagId], t.Source.ToString().ToLowerInvariant()))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList(),
        key.DecryptOrNull(ai?.SummaryEncrypted, Purpose.Summary),
        e.ContentEncrypted.Length > 0 && ai?.ProcessedHash != e.ContentHash,
        ai?.ProcessedAt, ai?.Error);

    /// <summary>Saves the day's text. <paramref name="baseVersion"/> is the version the edit started from (0 for a new day).</summary>
    public async Task<SaveResult> SaveAsync(string userId, DateOnly date, string? content, int baseVersion, string reason = "edit")
    {
        var key = await KeyAsync(userId);
        var text = Normalize(content);
        if (text.Length > MaxContentChars) throw new ArgumentException("This entry is too long (over 1,000,000 characters).");
        var hash = ContentHash(key, text);

        var entry = await db.Entries.FirstOrDefaultAsync(e => e.UserId == userId && e.EntryDate == date);
        if (entry is null)
        {
            if (baseVersion != 0) return new SaveResult(SaveStatus.Conflict, null);   // deleted elsewhere
            if (text.Length == 0) return new SaveResult(SaveStatus.Unchanged, null);
            entry = new JournalEntry
            {
                UserId = userId, EntryDate = date,
                ContentEncrypted = key.Encrypt(text, Purpose.EntryContent),
                ContentHash = hash, WordCount = MarkdownText.WordCount(text),
            };
            db.Entries.Add(entry);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                // Another device created this day at the same moment.
                db.Entry(entry).State = EntityState.Detached;
                var current = await db.Entries.AsNoTracking().FirstOrDefaultAsync(e => e.UserId == userId && e.EntryDate == date);
                return new SaveResult(SaveStatus.Conflict, current);
            }
            return new SaveResult(SaveStatus.Saved, entry);
        }

        if (entry.Version != baseVersion) return new SaveResult(SaveStatus.Conflict, entry);
        if (entry.ContentHash == hash) return new SaveResult(SaveStatus.Unchanged, entry);

        var oldText = Decrypt(key, entry);
        await KeepRevisionAsync(key, entry, oldText, text, reason);

        entry.ContentEncrypted = text.Length == 0 ? "" : key.Encrypt(text, Purpose.EntryContent);
        entry.ContentHash = hash;
        entry.WordCount = MarkdownText.WordCount(text);
        entry.UpdatedAt = DateTime.UtcNow;
        entry.Version++;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var current = await db.Entries.AsNoTracking().FirstOrDefaultAsync(e => e.UserId == userId && e.EntryDate == date);
            return new SaveResult(SaveStatus.Conflict, current);
        }
        return new SaveResult(SaveStatus.Saved, entry);
    }

    private async Task KeepRevisionAsync(UserKey key, JournalEntry entry, string oldText, string newText, string reason)
    {
        if (oldText.Length == 0) return;
        var last = await db.EntryRevisions.Where(r => r.EntryId == entry.Id).OrderByDescending(r => r.SavedAt)
            .Select(r => (DateTime?)r.SavedAt).FirstOrDefaultAsync();
        // Always keep the old text before a big deletion or a non-typing change (import, restore).
        var bigDeletion = newText.Length < oldText.Length / 2;
        var due = last is null || DateTime.UtcNow - last.Value >= RevisionInterval;
        if (!due && !bigDeletion && reason == "edit") return;

        db.EntryRevisions.Add(new EntryRevision
        {
            EntryId = entry.Id, UserId = entry.UserId,
            ContentEncrypted = key.Encrypt(oldText, Purpose.RevisionContent),
            WordCount = entry.WordCount, SavedAt = DateTime.UtcNow, Reason = reason,
        });
        var excess = await db.EntryRevisions.Where(r => r.EntryId == entry.Id).OrderByDescending(r => r.SavedAt)
            .Skip(MaxRevisionsPerEntry - 1).Select(r => r.Id).ToListAsync();
        if (excess.Count > 0) await db.EntryRevisions.Where(r => excess.Contains(r.Id)).ExecuteDeleteAsync();
    }

    /// <summary>Sets the tags the user chose for a day. AI tags the user removes are remembered so the AI won't add them back.</summary>
    public async Task<JournalEntry> SetTagsAsync(string userId, DateOnly date, IEnumerable<string> names)
    {
        var key = await KeyAsync(userId);
        var entry = await db.Entries.Include(e => e.Tags).Include(e => e.Ai).FirstOrDefaultAsync(e => e.UserId == userId && e.EntryDate == date);
        if (entry is null)
        {
            // Tagging a day before writing in it creates the (empty) day.
            entry = new JournalEntry { UserId = userId, EntryDate = date, ContentHash = ContentHash(key, "") };
            db.Entries.Add(entry);
            await db.SaveChangesAsync();
        }
        var wanted = await tags.GetOrCreateAsync(userId, key, names.Take(TagService.MaxPerEntry));
        var wantedIds = wanted.Select(t => t.Id).ToHashSet();
        var names2 = await tags.NamesAsync(userId, key);

        var removedAi = entry.Tags.Where(t => t.Source == TagSource.Ai && !wantedIds.Contains(t.TagId)).Select(t => names2.GetValueOrDefault(t.TagId)).OfType<string>().ToList();
        if (removedAi.Count > 0)
        {
            var rejected = RejectedTags(key, entry.Ai);
            rejected.UnionWith(removedAi.Select(n => n.ToLowerInvariant()));
            AiDataFor(entry).RejectedTagsEncrypted = key.Encrypt(JsonSerializer.Serialize(rejected.Take(200)), Purpose.RejectedTags);
        }
        foreach (var t in entry.Tags.Where(t => !wantedIds.Contains(t.TagId)).ToList()) entry.Tags.Remove(t);
        foreach (var t in wanted.Where(t => entry.Tags.All(x => x.TagId != t.Id)))
            entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = t.Id, Source = TagSource.User });
        entry.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await tags.DeleteUnusedAsync(userId);
        return entry;
    }

    /// <summary>The entry's AI data row (tracked), created if it doesn't exist yet. The entry must be loaded with Include(e => e.Ai).</summary>
    public static EntryAiData AiDataFor(JournalEntry entry) =>
        entry.Ai ??= new EntryAiData { EntryId = entry.Id, UserId = entry.UserId };

    public static HashSet<string> RejectedTags(UserKey key, EntryAiData? ai)
    {
        var json = key.DecryptOrNull(ai?.RejectedTagsEncrypted, Purpose.RejectedTags);
        if (json is null) return new(StringComparer.OrdinalIgnoreCase);
        try { return new(JsonSerializer.Deserialize<List<string>>(json) ?? [], StringComparer.OrdinalIgnoreCase); }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
    }
}
