using System.Text.Json;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public enum SaveStatus { Saved, Unchanged, Conflict }

/// <summary>
/// Which entry a request means: any entry by its id, or a day by its date. A day can have several entries,
/// all equal; a date names its first (made when first written in), so a blank day can be written in by date.
/// </summary>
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
        return q.Where(e => e.UserId == userId && e.Precision == DatePrecision.Day && e.EntryDate == d).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id);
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

    /// <summary>An entry's tags as the app shows them: journals first (with their colors), then the rest, each by name.</summary>
    public static List<TagDto> TagDtos(IEnumerable<EntryTag> entryTags, Dictionary<int, string> tagNames) =>
        entryTags.Where(t => tagNames.ContainsKey(t.TagId))
            .Select(t =>
            {
                var info = tagNames as TagNames;
                var color = info?.Journals.GetValueOrDefault(t.TagId);
                return new TagDto(t.TagId, tagNames[t.TagId], t.Source.ToString().ToLowerInvariant(), color is not null, color,
                    info?.Private.Contains(t.TagId) == true, (info?.Kinds.GetValueOrDefault(t.TagId) ?? TagKind.Topic).ToString().ToLowerInvariant());
            })
            .OrderBy(t => t.Journal ? 0 : 1).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The day as the app shows it. <paramref name="ai"/> is the entry's AI data (pass it explicitly so it's never left out by accident).</summary>
    public EntryDto ToDto(UserKey key, JournalEntry e, IEnumerable<EntryTag> entryTags, Dictionary<int, string> tagNames, EntryAiData? ai) => new(
        e.Id, e.EntryDate.ToString("yyyy-MM-dd"), Decrypt(key, e), e.Version, e.WordCount, e.CreatedAt, e.UpdatedAt,
        TagDtos(entryTags, tagNames),
        CurrentSummary(key, e, ai),
        e.ContentEncrypted.Length > 0 && ai?.ProcessedHash != e.ContentHash,
        ai?.ProcessedAt, ai?.Error,
        e.Precision.ToString().ToLowerInvariant(), Period.Of(e).Key, e.Precision == DatePrecision.Day ? null : DecryptTitle(key, e),
        e.Starred, PhotoService.Dtos(e.Photos), e.Blurred, Blur.Current(key, e, ai), VoiceNoteService.Dtos(e.VoiceNotes));

    /// <summary>Blurs (or stops blurring) a whole entry. Like starring, not an edit: the version doesn't change.</summary>
    public async Task<JournalEntry?> SetBlurredAsync(string userId, EntryRef r, bool blurred)
    {
        var entry = await FindOrCreateDayAsync(userId, r);
        if (entry is null) return null;
        entry.Blurred = blurred;
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>
    /// The person said no to the AI's suggestion of what to blur (or took it some other way): it's put aside,
    /// and those passages aren't suggested again.
    /// </summary>
    public async Task<bool> DismissBlurSuggestionAsync(string userId, Guid id)
    {
        var entry = await db.Entries.Include(e => e.Ai).FirstOrDefaultAsync(e => e.Id == id && e.UserId == userId);
        if (entry is null) return false;
        if (entry.Ai is not { } ai) return true;
        var key = await KeyAsync(userId);
        var rejected = Blur.Rejected(key, ai);
        if (Blur.Stored(key, entry, ai) is { } s)
        {
            if (s.Whole) rejected.Add(Blur.WholeKey);
            foreach (var p in s.Parts) rejected.Add(p.Quote);
            ai.BlurRejectedEncrypted = Blur.SealRejected(key, rejected);
        }
        ai.BlurSuggestionEncrypted = null;
        await db.SaveChangesAsync();
        return true;
    }

    public const int MinMood = 1, MaxMood = 5;

    /// <summary>A day's rating (1–5) from its stored form, or null.</summary>
    public static int? DecryptMood(UserKey key, string? encrypted) =>
        key.DecryptOrNull(encrypted, Purpose.EntryMood) is { } s && int.TryParse(s, out var m) && m is >= MinMood and <= MaxMood ? m : null;

    public static string EncryptMood(UserKey key, int mood) =>
        key.Encrypt(mood.ToString(System.Globalization.CultureInfo.InvariantCulture), Purpose.EntryMood);

    /// <summary>The ratings of these days (or of every day, when null), by date.</summary>
    public async Task<Dictionary<DateOnly, int>> MoodsAsync(string userId, IEnumerable<DateOnly>? days = null)
    {
        var key = await KeyAsync(userId);
        var q = db.DayRatings.AsNoTracking().Where(r => r.UserId == userId);
        if (days is not null) { var list = days.Distinct().ToList(); q = q.Where(r => list.Contains(r.Date)); }
        var rows = await q.ToListAsync();
        return rows.Select(r => (r.Date, mood: DecryptMood(key, r.MoodEncrypted))).Where(x => x.mood is not null).ToDictionary(x => x.Date, x => x.mood!.Value);
    }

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

    /// <summary>
    /// Rates a day 1–5, or clears its rating (null). The rating belongs to the day, not to any of its
    /// entries, so a day can be rated before (or without) writing anything. <paramref name="onlyIfUnrated"/>
    /// fills in a missing rating without replacing one (imports).
    /// </summary>
    public async Task SetMoodAsync(string userId, DateOnly date, int? mood, bool onlyIfUnrated = false)
    {
        if (mood is { } m && (m < MinMood || m > MaxMood)) throw new ArgumentException("Ratings go from 1 to 5.");
        var row = await db.DayRatings.FirstOrDefaultAsync(r => r.UserId == userId && r.Date == date);
        if (row is not null && onlyIfUnrated) return;
        if (mood is null) { if (row is not null) db.DayRatings.Remove(row); }
        else if (row is null) db.DayRatings.Add(new DayRating { UserId = userId, Date = date, MoodEncrypted = EncryptMood(await KeyAsync(userId), mood.Value) });
        else row.MoodEncrypted = EncryptMood(await KeyAsync(userId), mood.Value);
        await db.SaveChangesAsync();
    }

    /// <summary>The entry named; a day not written in yet is made (not saved until the caller saves).</summary>
    public async Task<JournalEntry?> FindOrCreateDayAsync(string userId, EntryRef r)
    {
        var entry = await r.In(db.Entries.Include(e => e.Tags).Include(e => e.Ai), userId).FirstOrDefaultAsync();
        if (entry is not null || r.Date is not { } date) return entry;
        entry = new JournalEntry { UserId = userId, EntryDate = date, ContentHash = ContentHash(await KeyAsync(userId), "") };
        db.Entries.Add(entry);
        return entry;
    }

    /// <summary>The person's default journal, while it's still a journal that isn't private: new writing starts with its hashtag (put there by the app's editor; here for writing that comes in whole).</summary>
    public async Task<int?> DefaultJournalAsync(string userId)
    {
        var id = await db.Users.Where(u => u.Id == userId).Select(u => u.DefaultJournalId).FirstOrDefaultAsync();
        if (id is null) return null;
        return await db.Tags.AnyAsync(t => t.Id == id && t.UserId == userId && t.Kind == TagKind.Journal && !t.Private) ? id : null;
    }

    /// <summary>
    /// Turns the entry's ticked journals into hashtags in its text (<see cref="JournalSections.File"/>); a private journal stays
    /// ticked. The text before is kept in the earlier versions, the version goes up, and a summary still fits (only hashtags changed).
    /// The entry's tags and AI data must be loaded; saved by the caller.
    /// </summary>
    public async Task WriteHashtagsAsync(UserKey key, JournalEntry entry, IReadOnlyDictionary<string, int> journals, Func<int, string> name)
    {
        var ids = journals.Values.ToHashSet();
        var ticked = entry.Tags.Where(t => t.Source != TagSource.Section && ids.Contains(t.TagId)).ToList();
        if (ticked.Count == 0) return;
        var old = Decrypt(key, entry);
        var text = Normalize(JournalSections.File(old, journals, ticked.Select(t => t.TagId).OrderBy(name, StringComparer.OrdinalIgnoreCase), name));
        if (text.Length > MaxContentChars) return;
        if (text != old) await RetextAsync(key, entry, old, text);
        var named = JournalSections.Named(text, journals);
        foreach (var t in ticked.Where(t => named.Contains(t.TagId))) t.Source = TagSource.Section;
    }

    /// <summary>New text for an entry that differs only in its hashtags: what the AI made from it still fits.</summary>
    public async Task RetextAsync(UserKey key, JournalEntry entry, string old, string text)
    {
        await KeepRevisionAsync(key, entry, old, text, "hashtags");
        var hash = ContentHash(key, text);
        if (entry.Ai is { } ai && ai.ProcessedHash == entry.ContentHash) ai.ProcessedHash = hash;
        entry.ContentEncrypted = text.Length == 0 ? "" : key.Encrypt(text, Purpose.EntryContent);
        entry.ContentHash = hash;
        entry.WordCount = MarkdownText.WordCount(text);
        entry.Version++;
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

    /// <summary>
    /// Files the entry in the journals its hashtags name (<see cref="JournalSections"/>), and out of those whose hashtag is
    /// gone. Private journals (ticked under the entry) aren't touched. The entry's tags must be loaded; saved with the entry's own change.
    /// </summary>
    public async Task SyncSectionsAsync(UserKey key, JournalEntry entry, string text)
    {
        var filed = entry.Tags.Any(t => t.Source == TagSource.Section);
        if (!filed && !text.Contains('#')) return;
        var named = JournalSections.Named(text, await tags.HashtagsAsync(entry.UserId, key));
        foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Section && !named.Contains(t.TagId)).ToList()) entry.Tags.Remove(t);
        foreach (var t in entry.Tags.Where(t => named.Contains(t.TagId))) t.Source = TagSource.Section;
        foreach (var id in named.Where(id => entry.Tags.All(t => t.TagId != id)))
            entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = id, Source = TagSource.Section });
    }

    public Task<SaveResult> SaveAsync(string userId, DateOnly date, string? content, int baseVersion, string reason = "edit") =>
        SaveAsync(userId, EntryRef.Day(date), content, baseVersion, reason);

    /// <summary>
    /// Saves an entry's text. <paramref name="baseVersion"/> is the version the edit started from (0 for a new day).
    /// A day's entry is created when first written (by date); any other entry is created with <see cref="CreateAsync"/>.
    /// </summary>
    public async Task<SaveResult> SaveAsync(string userId, EntryRef r, string? content, int baseVersion, string reason = "edit")
    {
        var key = await KeyAsync(userId);
        var text = Normalize(content);
        if (text.Length > MaxContentChars) throw new ArgumentException("This entry is too long (over 1,000,000 characters).");
        var hash = ContentHash(key, text);

        var entry = await r.In(db.Entries.Include(e => e.Tags), userId).FirstOrDefaultAsync();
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
            await SyncSectionsAsync(key, entry, text);
            db.Entries.Add(entry);
            await db.SaveChangesAsync();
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
        await SyncSectionsAsync(key, entry, text);
        try { await db.SaveChangesAsync(); }
        // (Two saves at once can also meet on a journal both just named.)
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            var current = await r.In(db.Entries.AsNoTracking(), userId).FirstOrDefaultAsync();
            return new SaveResult(SaveStatus.Conflict, current);
        }
        return new SaveResult(SaveStatus.Saved, entry);
    }

    /// <summary>
    /// Keeps text in an entry's history without changing the entry: an offline draft that would otherwise have been
    /// saved over a newer version. The person can restore it from the history.
    /// </summary>
    public async Task KeepAsRevisionAsync(JournalEntry entry, string text, string reason)
    {
        var key = await KeyAsync(entry.UserId);
        var t = Normalize(text);
        db.EntryRevisions.Add(new EntryRevision
        {
            EntryId = entry.Id, UserId = entry.UserId, ContentEncrypted = key.Encrypt(t, Purpose.RevisionContent),
            WordCount = MarkdownText.WordCount(t), SavedAt = DateTime.UtcNow, Reason = reason,
        });
        await db.SaveChangesAsync();
        var excess = await db.EntryRevisions.Where(r => r.EntryId == entry.Id).OrderByDescending(r => r.SavedAt)
            .Skip(MaxRevisionsPerEntry).Select(r => r.Id).ToListAsync();
        if (excess.Count > 0) await db.EntryRevisions.Where(r => excess.Contains(r.Id)).ExecuteDeleteAsync();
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
    /// Creates an entry: a day's (the caller checked it has none, <see cref="DayCombiner.TakenByAsync"/>), or one for a range,
    /// month or year (any number of each). A title is optional (days have none); the text can be written later.
    /// It goes in <paramref name="journal"/>: by its hashtag, or ticked when it's private. With none given, text without hashtags
    /// goes in the person's default one (not imports: they bring their own).
    /// </summary>
    public async Task<JournalEntry> CreateAsync(string userId, Period period, string? title, string? content, string reason = "edit", int? journal = null)
    {
        var key = await KeyAsync(userId);
        var text = Normalize(content);
        var hashtags = await tags.HashtagsAsync(userId, key);
        var into = journal ?? (reason != "import" && text.Length > 0 && JournalSections.Named(text, hashtags).Count == 0 ? await DefaultJournalAsync(userId) : null);
        if (into is { } file && hashtags.Values.Contains(file))
        {
            var names = await tags.NamesAsync(userId, key);
            text = Normalize(JournalSections.File(text, hashtags, [file], id => names[id]));
        }
        if (text.Length > MaxContentChars) throw new ArgumentException("This entry is too long (over 1,000,000 characters).");
        var t = period.IsDay ? "" : NormalizeTitle(title);
        var entry = new JournalEntry
        {
            UserId = userId,
            ContentEncrypted = text.Length == 0 ? "" : key.Encrypt(text, Purpose.EntryContent),
            ContentHash = ContentHash(key, text), WordCount = MarkdownText.WordCount(text),
            TitleEncrypted = t.Length == 0 ? "" : key.Encrypt(t, Purpose.EntryTitle),
        };
        period.ApplyTo(entry);
        if (journal is { } j) entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = j, Source = TagSource.User });
        await SyncSectionsAsync(key, entry, text);
        db.Entries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>Moves an entry to another day, range, month or year, and/or retitles it (days have no title). Null if there's no such entry.</summary>
    public async Task<JournalEntry?> SetPeriodAsync(string userId, Guid id, Period period, string? title)
    {
        var key = await KeyAsync(userId);
        var entry = await db.Entries.FirstOrDefaultAsync(e => e.UserId == userId && e.Id == id);
        if (entry is null) return null;
        var t = period.IsDay ? "" : NormalizeTitle(title);
        var changed = Period.Of(entry) != period || DecryptTitle(key, entry) != t;
        if (!changed) return entry;
        period.ApplyTo(entry);
        entry.TitleEncrypted = t.Length == 0 ? "" : key.Encrypt(t, Purpose.EntryTitle);
        entry.UpdatedAt = DateTime.UtcNow;
        // The AI is told the entry's date and title, so its summary is redone too.
        await MarkAiOutOfDateAsync(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    public Task<JournalEntry?> SetTagsAsync(string userId, DateOnly date, IEnumerable<string> names) => SetTagsAsync(userId, EntryRef.Day(date), names);

    /// <summary>
    /// Sets the tags the user chose for an entry (a day that doesn't exist yet is created). AI tags the user removes are
    /// remembered so the AI won't add them back. Journals are hashtags in the text: one named here gets its hashtag, and one left out
    /// stays as long as its hashtag does (private journals are ticked, so they come and go here). Null when an entry named by id doesn't exist.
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
        foreach (var t in entry.Tags.Where(t => !wantedIds.Contains(t.TagId) && t.Source != TagSource.Section).ToList()) entry.Tags.Remove(t);
        foreach (var t in wanted.Where(t => entry.Tags.All(x => x.TagId != t.Id)))
            entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = t.Id, Source = TagSource.User });
        await WriteHashtagsAsync(key, entry, await tags.HashtagsAsync(userId, key), id => names2[id]);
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
