using System.Text.Json;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public enum SaveStatus { Saved, Unchanged, Conflict }

/// <summary>Which entry a request means: a day, by its date (created when first written), or any entry by its id.</summary>
public readonly record struct EntryRef(DateOnly? Date, Guid? Id)
{
    public static EntryRef Day(DateOnly d) => new(d, null);
    public static EntryRef Of(Guid id) => new(null, id);

    /// <summary>"2026-06-01" (a day) or an entry id.</summary>
    public static bool TryParse(string? s, out EntryRef r)
    {
        r = default;
        if (Guid.TryParse(s, out var id)) { r = Of(id); return true; }
        if (Period.TryParse(s, out var p) && p.IsDay) { r = Day(p.Start); return true; }
        return false;
    }

    public IQueryable<JournalEntry> In(IQueryable<JournalEntry> q, string userId)
    {
        if (Id is { } id) return q.Where(e => e.UserId == userId && e.Id == id);
        var d = Date!.Value;
        return q.Where(e => e.UserId == userId && e.Precision == DatePrecision.Day && e.EntryDate == d);
    }
}
public record SaveResult(SaveStatus Status, JournalEntry? Entry);

/// <summary>
/// Reading and writing entries. Saves are optimistic: each names the version
/// it edited, so two devices editing the same day never silently overwrite
/// each other. Earlier text is kept as revisions (at most every few minutes,
/// and always before a large deletion), so mistakes can be undone.
/// </summary>
public class EntryService(AppDbContext db, EncryptionService encryption, TagService tags)
{
    public const int MaxContentChars = 1_000_000, MaxTitleChars = 200;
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

    public static string DecryptTitle(UserKey key, JournalEntry e) =>
        e.TitleEncrypted.Length == 0 ? "" : key.Decrypt(e.TitleEncrypted, Purpose.EntryTitle);

    /// <summary>A title as stored: one line, trimmed, at most <see cref="MaxTitleChars"/> characters.</summary>
    public static string NormalizeTitle(string? title)
    {
        var t = string.Join(' ', (title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= MaxTitleChars ? t : t[..MaxTitleChars].TrimEnd();
    }

    /// <summary>The AI's data for an entry (its own table), or null.</summary>
    public Task<EntryAiData?> AiDataAsync(Guid entryId) =>
        db.EntryAiData.AsNoTracking().FirstOrDefaultAsync(a => a.EntryId == entryId);

    /// <summary>An entry's tags as the app shows them: journals first (with their colours), then the rest, each by name.</summary>
    public static List<TagDto> TagDtos(IEnumerable<EntryTag> entryTags, Dictionary<int, string> tagNames) =>
        entryTags.Where(t => tagNames.ContainsKey(t.TagId))
            .Select(t => (tagNames as TagNames)?.Journals.TryGetValue(t.TagId, out var color) == true
                ? new TagDto(t.TagId, tagNames[t.TagId], t.Source.ToString().ToLowerInvariant(), true, color)
                : new TagDto(t.TagId, tagNames[t.TagId], t.Source.ToString().ToLowerInvariant()))
            .OrderBy(t => t.Journal ? 0 : 1).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The day as the app shows it. <paramref name="ai"/> is the entry's AI data (pass it explicitly so it's never left out by accident).</summary>
    public EntryDto ToDto(UserKey key, JournalEntry e, IEnumerable<EntryTag> entryTags, Dictionary<int, string> tagNames, EntryAiData? ai) => new(
        e.Id, e.EntryDate.ToString("yyyy-MM-dd"), Decrypt(key, e), e.Version, e.WordCount, e.CreatedAt, e.UpdatedAt,
        TagDtos(entryTags, tagNames),
        CurrentSummary(key, e, ai),
        e.ContentEncrypted.Length > 0 && ai?.ProcessedHash != e.ContentHash,
        ai?.ProcessedAt, ai?.Error,
        e.Precision.ToString().ToLowerInvariant(), Period.Of(e).Key, e.Precision == DatePrecision.Day ? null : DecryptTitle(key, e),
        e.Starred, DecryptMood(key, e));

    public const int MinMood = 1, MaxMood = 5;

    /// <summary>The day's rating (1–5), or null.</summary>
    public static int? DecryptMood(UserKey key, JournalEntry e) =>
        key.DecryptOrNull(e.MoodEncrypted, Purpose.EntryMood) is { } s && int.TryParse(s, out var m) && m is >= MinMood and <= MaxMood ? m : null;

    public static string? EncryptMood(UserKey key, int? mood) =>
        mood is { } m ? key.Encrypt(m.ToString(System.Globalization.CultureInfo.InvariantCulture), Purpose.EntryMood) : null;

    /// <summary>
    /// Stars or unstars an entry. A day that doesn't exist yet is created (like tagging it).
    /// Not an edit of the text: the version doesn't change, so it can't conflict with a save.
    /// </summary>
    public async Task<JournalEntry?> SetStarredAsync(string userId, EntryRef r, bool starred)
    {
        var entry = await FindOrCreateDayAsync(userId, r);
        if (entry is null) return null;
        entry.Starred = starred;
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>Rates a day 1–5, or clears its rating (null). Days only; a day not yet written is created.</summary>
    public async Task<JournalEntry?> SetMoodAsync(string userId, DateOnly date, int? mood)
    {
        if (mood is { } m && (m < MinMood || m > MaxMood)) throw new ArgumentException("Ratings go from 1 to 5.");
        var entry = await FindOrCreateDayAsync(userId, EntryRef.Day(date));
        entry!.MoodEncrypted = EncryptMood(await KeyAsync(userId), mood);
        await db.SaveChangesAsync();
        return entry;
    }

    private async Task<JournalEntry?> FindOrCreateDayAsync(string userId, EntryRef r)
    {
        var entry = await r.In(db.Entries.Include(e => e.Tags).Include(e => e.Ai), userId).FirstOrDefaultAsync();
        if (entry is not null || r.Date is not { } date) return entry;
        entry = new JournalEntry { UserId = userId, EntryDate = date, ContentHash = ContentHash(await KeyAsync(userId), "") };
        db.Entries.Add(entry);
        return entry;
    }

    /// <summary>
    /// The AI summary, but only while it describes the entry as it is now. A
    /// summary of an earlier version is never shown, exported, searched or
    /// given to Ask: the entry is summarized again once it's left alone.
    /// </summary>
    public static string? CurrentSummary(UserKey key, JournalEntry e, EntryAiData? ai) =>
        ai is not null && ai.ProcessedHash == e.ContentHash ? key.DecryptOrNull(ai.SummaryEncrypted, Purpose.Summary) : null;

    /// <summary>
    /// The entry changed: its summary no longer fits, so it's dropped, and the
    /// AI's work is marked out of date so the background pass redoes it once the
    /// entry has been left alone for a while (<see cref="Ai.AiBackgroundService.Settle"/>).
    /// Its search fingerprint stays until then, so searching by meaning keeps working.
    /// Saved with the entry's own change.
    /// </summary>
    private async Task MarkAiOutOfDateAsync(JournalEntry entry)
    {
        var ai = entry.Ai ?? await db.EntryAiData.FirstOrDefaultAsync(a => a.EntryId == entry.Id);
        if (ai is null) return;
        ai.SummaryEncrypted = null;
        ai.ProcessedHash = null;
    }

    public Task<SaveResult> SaveAsync(string userId, DateOnly date, string? content, int baseVersion, string reason = "edit") =>
        SaveAsync(userId, EntryRef.Day(date), content, baseVersion, reason);

    /// <summary>
    /// Saves an entry's text. <paramref name="baseVersion"/> is the version the edit started from (0 for a new day).
    /// A day is created when first written; month and year entries are created with <see cref="CreateAsync"/>.
    /// </summary>
    public async Task<SaveResult> SaveAsync(string userId, EntryRef r, string? content, int baseVersion, string reason = "edit")
    {
        var key = await KeyAsync(userId);
        var text = Normalize(content);
        if (text.Length > MaxContentChars) throw new ArgumentException("This entry is too long (over 1,000,000 characters).");
        var hash = ContentHash(key, text);

        var entry = await r.In(db.Entries, userId).FirstOrDefaultAsync();
        if (entry is null)
        {
            if (baseVersion != 0 || r.Date is not { } date) return new SaveResult(SaveStatus.Conflict, null);   // deleted elsewhere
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
                var current = await r.In(db.Entries.AsNoTracking(), userId).FirstOrDefaultAsync();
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
        await MarkAiOutOfDateAsync(entry);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var current = await r.In(db.Entries.AsNoTracking(), userId).FirstOrDefaultAsync();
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

    /// <summary>
    /// Creates a month or year entry (any number per period). Its title is
    /// optional; the text can be written later.
    /// </summary>
    public async Task<JournalEntry> CreateAsync(string userId, Period period, string? title, string? content, string reason = "edit")
    {
        if (period.IsDay) throw new ArgumentException("Days are created by writing in them.");
        var key = await KeyAsync(userId);
        var text = Normalize(content);
        if (text.Length > MaxContentChars) throw new ArgumentException("This entry is too long (over 1,000,000 characters).");
        var t = NormalizeTitle(title);
        var entry = new JournalEntry
        {
            UserId = userId,
            ContentEncrypted = text.Length == 0 ? "" : key.Encrypt(text, Purpose.EntryContent),
            ContentHash = ContentHash(key, text), WordCount = MarkdownText.WordCount(text),
            TitleEncrypted = t.Length == 0 ? "" : key.Encrypt(t, Purpose.EntryTitle),
        };
        period.ApplyTo(entry);
        db.Entries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>Moves a month or year entry to another month or year, and/or retitles it. Null if there's no such entry; days can't be changed this way.</summary>
    public async Task<JournalEntry?> SetPeriodAsync(string userId, Guid id, Period period, string? title)
    {
        if (period.IsDay) throw new ArgumentException("Choose a month or a year.");
        var key = await KeyAsync(userId);
        var entry = await db.Entries.FirstOrDefaultAsync(e => e.UserId == userId && e.Id == id);
        if (entry is null) return null;
        if (entry.Precision == DatePrecision.Day) throw new ArgumentException("Only month and year entries can be moved.");
        var t = NormalizeTitle(title);
        var changed = Period.Of(entry) != period || DecryptTitle(key, entry) != t;
        if (!changed) return entry;
        period.ApplyTo(entry);
        entry.TitleEncrypted = t.Length == 0 ? "" : key.Encrypt(t, Purpose.EntryTitle);
        entry.UpdatedAt = DateTime.UtcNow;
        // The AI is told the entry's month or year and title, so its summary is redone too.
        await MarkAiOutOfDateAsync(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    public Task<JournalEntry?> SetTagsAsync(string userId, DateOnly date, IEnumerable<string> names) => SetTagsAsync(userId, EntryRef.Day(date), names);

    /// <summary>
    /// Sets the tags the user chose for an entry (a day that doesn't exist yet is created). AI tags the user removes are
    /// remembered so the AI won't add them back. Null when an entry named by id doesn't exist.
    /// </summary>
    public async Task<JournalEntry?> SetTagsAsync(string userId, EntryRef r, IEnumerable<string> names)
    {
        var key = await KeyAsync(userId);
        var entry = await r.In(db.Entries.Include(e => e.Tags).Include(e => e.Ai), userId).FirstOrDefaultAsync();
        if (entry is null)
        {
            if (r.Date is not { } date) return null;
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
