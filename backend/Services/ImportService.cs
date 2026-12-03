using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

public enum ImportConflict { Append, Replace, Skip }

public record ImportDay(string Date, int Words, string Action, int Tags, string Preview);
public record ImportResult(int Created, int Appended, int Replaced, int Skipped, int Unchanged, List<ImportDay> Days, List<string> Warnings, bool DryRun);

/// <summary>
/// Applies parsed import days to the journal. A day that already has text is
/// appended to, replaced (its old text kept as a revision) or skipped, as the
/// user chose. A dry run reports exactly what a real run would do.
/// </summary>
public class ImportService(AppDbContext db, EntryService entries, TagService tags)
{
    public async Task<ImportResult> ApplyAsync(string userId, ImportParseResult parsed, ImportConflict conflict, bool dryRun)
    {
        var key = await entries.KeyAsync(userId);
        var dates = parsed.Entries.Select(e => e.Date).ToList();
        var existing = await db.Entries.AsNoTracking().Where(e => e.UserId == userId && dates.Contains(e.EntryDate))
            .ToDictionaryAsync(e => e.EntryDate);
        int created = 0, appended = 0, replaced = 0, skipped = 0, unchanged = 0;
        var days = new List<ImportDay>();

        foreach (var item in parsed.Entries)
        {
            if (item.Date < EntryService.MinDate || item.Date > EntryService.MaxDate) continue;
            var incoming = EntryService.Normalize(item.Markdown);
            existing.TryGetValue(item.Date, out var current);
            var currentText = current is null ? "" : entries.Decrypt(key, current);
            string action;
            string? newText;
            if (incoming.Length == 0 && item.Tags.Count == 0) { action = "empty"; newText = null; skipped++; }
            else if (currentText.Length == 0) { action = "create"; newText = incoming; created++; }
            else if (EntryService.Normalize(currentText) == incoming || (incoming.Length > 0 && currentText.Contains(incoming.Trim(), StringComparison.Ordinal)))
            { action = "unchanged"; newText = null; unchanged++; }
            else if (conflict == ImportConflict.Skip) { action = "skip"; newText = null; skipped++; }
            else if (conflict == ImportConflict.Replace) { action = "replace"; newText = incoming; replaced++; }
            else { action = "append"; newText = currentText.TrimEnd() + "\n\n" + incoming; appended++; }

            days.Add(new ImportDay(item.Date.ToString("yyyy-MM-dd"), MarkdownText.WordCount(incoming), action, item.Tags.Count,
                Preview(incoming)));
            if (dryRun) continue;

            if (newText is not null && newText.Length > 0)
            {
                var res = await entries.SaveAsync(userId, item.Date, newText, current?.Version ?? 0, reason: "import");
                if (res.Status == SaveStatus.Conflict)
                {
                    // Changed during the import: append to whatever is there now.
                    var latest = await db.Entries.AsNoTracking().FirstAsync(e => e.UserId == userId && e.EntryDate == item.Date);
                    await entries.SaveAsync(userId, item.Date, entries.Decrypt(key, latest).TrimEnd() + "\n\n" + incoming, latest.Version, "import");
                }
            }
            if (action is not "skip" && (item.Tags.Count > 0 || item.Summary is not null))
                await AddTagsAndSummaryAsync(userId, key, item);
            db.ChangeTracker.Clear();
        }
        return new ImportResult(created, appended, replaced, skipped, unchanged, days, parsed.Warnings, dryRun);
    }

    private async Task AddTagsAndSummaryAsync(string userId, UserKey key, ImportedEntry item)
    {
        var entry = await db.Entries.Include(e => e.Tags).Include(e => e.Ai).FirstOrDefaultAsync(e => e.UserId == userId && e.EntryDate == item.Date);
        if (entry is null)
        {
            entry = new JournalEntry { UserId = userId, EntryDate = item.Date, ContentHash = EntryService.ContentHash(key, "") };
            db.Entries.Add(entry);
            await db.SaveChangesAsync();
        }
        var found = await tags.GetOrCreateAsync(userId, key, item.Tags);
        foreach (var t in found)
            if (entry.Tags.All(x => x.TagId != t.Id) && entry.Tags.Count < TagService.MaxPerEntry)
                entry.Tags.Add(new EntryTag { EntryId = entry.Id, TagId = t.Id, Source = TagSource.Import });
        if (item.Summary is not null && entry.Ai?.SummaryEncrypted is null)
        {
            var data = EntryService.AiDataFor(entry);
            data.SummaryEncrypted = key.Encrypt(item.Summary.Length > 1000 ? item.Summary[..1000] : item.Summary, Purpose.Summary);
            // It describes the imported text: if that's exactly what the day holds now, it's up to date.
            if (entry.ContentHash == EntryService.ContentHash(key, EntryService.Normalize(item.Markdown)))
            {
                data.ProcessedHash = entry.ContentHash;
                data.ProcessedAt = DateTime.UtcNow;
            }
        }
        await db.SaveChangesAsync();
    }

    private static string Preview(string markdown)
    {
        var plain = MarkdownText.ToPlainText(markdown).Replace('\n', ' ');
        return plain.Length <= 140 ? plain : plain[..137] + "…";
    }
}
