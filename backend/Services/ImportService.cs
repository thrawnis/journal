using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public enum ImportConflict { Append, Replace, Skip }

/// <summary>What the import does with one entry. <c>Date</c> is the day, or "2019-06" / "2019" for a month or year entry (with its title).</summary>
public record ImportDay(string Date, int Words, string Action, int Tags, string Preview, string Precision = "day", string? Title = null);
public record ImportResult(int Created, int Appended, int Replaced, int Skipped, int Unchanged, List<ImportDay> Days, List<string> Warnings, bool DryRun);

/// <summary>
/// Applies parsed import entries to the journal. A day that already has text is
/// appended to, replaced (its old text kept as a revision) or skipped, as the
/// user chose. A month or year entry is matched to an existing one for the same
/// period with the same title (each matched once), and treated the same way;
/// otherwise it's added as a new entry. A dry run reports exactly what a real
/// run would do.
/// </summary>
public class ImportService(AppDbContext db, EntryService entries, TagService tags)
{
    public async Task<ImportResult> ApplyAsync(string userId, ImportParseResult parsed, ImportConflict conflict, bool dryRun)
    {
        var key = await entries.KeyAsync(userId);
        var dates = parsed.Entries.Where(e => e.Precision == DatePrecision.Day).Select(e => e.Date).ToList();
        var existing = await db.Entries.AsNoTracking().Where(e => e.UserId == userId && e.Precision == DatePrecision.Day && dates.Contains(e.EntryDate))
            .ToDictionaryAsync(e => e.EntryDate);
        // Month and year entries already in the journal for the periods being imported, by period and title.
        var periodStarts = parsed.Entries.Where(e => e.Precision != DatePrecision.Day).Select(e => e.Date).Distinct().ToList();
        var pool = periodStarts.Count == 0 ? [] : (await db.Entries.AsNoTracking()
                .Where(e => e.UserId == userId && e.Precision != DatePrecision.Day && periodStarts.Contains(e.EntryDate))
                .OrderBy(e => e.CreatedAt).ToListAsync())
            .Select(e => (entry: e, title: EntryService.DecryptTitle(key, e).ToLowerInvariant())).ToList();
        int created = 0, appended = 0, replaced = 0, skipped = 0, unchanged = 0;
        var days = new List<ImportDay>();

        foreach (var item in parsed.Entries)
        {
            var period = item.Period;
            if (period.Start < EntryService.MinDate || period.End > EntryService.MaxDate) continue;
            var title = period.IsDay ? "" : EntryService.NormalizeTitle(item.Title);
            var incoming = EntryService.Normalize(item.Markdown);
            JournalEntry? current;
            if (period.IsDay) existing.TryGetValue(item.Date, out current);
            else
            {
                var at = pool.FindIndex(p => p.entry.EntryDate == item.Date && p.entry.Precision == item.Precision && p.title == title.ToLowerInvariant());
                current = at < 0 ? null : pool[at].entry;
                if (at >= 0) pool.RemoveAt(at);
            }
            var currentText = current is null ? "" : entries.Decrypt(key, current);
            string action;
            string? newText;
            var marks = item.Starred || item.Mood is not null || item.Journals is { Count: > 0 };
            var nothing = incoming.Length == 0 && item.Tags.Count == 0 && !marks && (period.IsDay || title.Length == 0 || current is not null);
            if (nothing) { action = "empty"; newText = null; skipped++; }
            else if (currentText.Length == 0) { action = "create"; newText = incoming; created++; }
            else if (incoming.Length == 0 || EntryService.Normalize(currentText) == incoming || (incoming.Length > 0 && currentText.Contains(incoming.Trim(), StringComparison.Ordinal)))
            { action = "unchanged"; newText = null; unchanged++; }
            else if (conflict == ImportConflict.Skip) { action = "skip"; newText = null; skipped++; }
            else if (conflict == ImportConflict.Replace) { action = "replace"; newText = incoming; replaced++; }
            else { action = "append"; newText = currentText.TrimEnd() + "\n\n" + incoming; appended++; }

            days.Add(new ImportDay(period.Key, MarkdownText.WordCount(incoming), action, item.Tags.Count, Preview(incoming),
                item.Precision.ToString().ToLowerInvariant(), title.Length > 0 ? title : null));
            if (dryRun || action == "empty") continue;

            EntryRef target;
            if (period.IsDay) target = EntryRef.Day(item.Date);
            else if (current is null)
            {
                var made = await entries.CreateAsync(userId, period, title, newText, reason: "import");
                target = EntryRef.Of(made.Id);
                newText = null;
            }
            else target = EntryRef.Of(current.Id);

            if (newText is not null && newText.Length > 0)
            {
                var res = await entries.SaveAsync(userId, target, newText, current?.Version ?? 0, reason: "import");
                if (res.Status == SaveStatus.Conflict && await target.In(db.Entries.AsNoTracking(), userId).FirstOrDefaultAsync() is { } latest)
                {
                    // Changed during the import: append to whatever is there now.
                    await entries.SaveAsync(userId, target, entries.Decrypt(key, latest).TrimEnd() + "\n\n" + incoming, latest.Version, "import");
                }
            }
            if (action is not "skip" && (item.Tags.Count > 0 || item.Summary is not null || marks))
                await AddTagsAndSummaryAsync(userId, key, item, target);
            db.ChangeTracker.Clear();
        }
        return new ImportResult(created, appended, replaced, skipped, unchanged, days, parsed.Warnings, dryRun);
    }

    private async Task AddTagsAndSummaryAsync(string userId, UserKey key, ImportedEntry item, EntryRef target)
    {
        var entry = await target.In(db.Entries.Include(e => e.Tags).Include(e => e.Ai), userId).FirstOrDefaultAsync();
        if (entry is null)
        {
            if (target.Date is not { } date) return;
            entry = new JournalEntry { UserId = userId, EntryDate = date, ContentHash = EntryService.ContentHash(key, "") };
            db.Entries.Add(entry);
            await db.SaveChangesAsync();
        }
        // A star is added (never removed); a rating fills in a day that has none.
        if (item.Starred) entry.Starred = true;
        if (entry.Precision == DatePrecision.Day && entry.MoodEncrypted is null && JournalImport.ValidMood(item.Mood) is { } mood)
            entry.MoodEncrypted = EntryService.EncryptMood(key, mood);
        // Journals: made if missing (in the colour the file gives), and the entry put in them.
        var journals = JournalImport.CleanJournals(item.Journals) ?? [];
        var journalTags = await tags.GetOrCreateAsync(userId, key, journals.Select(j => j.Name));
        foreach (var t in journalTags)
            if (t.Kind != TagKind.Journal)
            {
                t.Kind = TagKind.Journal;
                t.KindByUser = true;
                t.Color = journals.FirstOrDefault(j => j.Name.Equals(key.Decrypt(t.NameEncrypted, Purpose.TagName), StringComparison.OrdinalIgnoreCase))?.Color
                    ?? Journals.DefaultColor;
            }
        var found = journalTags.Concat(await tags.GetOrCreateAsync(userId, key, item.Tags)).DistinctBy(t => t.Id);
        foreach (var t in found)
            if (entry.Tags.All(x => x.TagId != t.Id) && entry.Tags.Count < TagService.MaxPerEntry)
                entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = t.Id, Source = TagSource.Import });
        // An imported summary describes the imported text: it's kept only if that's exactly what the
        // entry holds now (otherwise it would be out of date, and the entry is summarized afresh).
        if (item.Summary is not null && EntryService.CurrentSummary(key, entry, entry.Ai) is null
            && entry.ContentEncrypted.Length > 0
            && entry.ContentHash == EntryService.ContentHash(key, EntryService.Normalize(item.Markdown)))
        {
            var data = EntryService.AiDataFor(entry);
            data.SummaryEncrypted = key.Encrypt(item.Summary.Length > 1000 ? item.Summary[..1000] : item.Summary, Purpose.Summary);
            data.ProcessedHash = entry.ContentHash;
            data.ProcessedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();
    }

    private static string Preview(string markdown)
    {
        var plain = MarkdownText.ToPlainText(markdown).Replace('\n', ' ');
        return plain.Length <= 140 ? plain : plain[..137] + "…";
    }
}
