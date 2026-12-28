using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services.Formats;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// What to do with an imported entry that matches one already in the journal (same dates and title)
/// but doesn't repeat its text: keep both (a day's text is added to its entry; range, month and year entries stay
/// separate), add to the existing one, replace its text, or skip the imported one. An imported entry whose text the journal already holds is never added again.
/// </summary>
public enum ImportConflict { Separate, Append, Replace, Skip }

/// <summary>
/// What the import does with one entry. <c>Date</c> is the day, or "2019-06-01/2019-06-05", "2019-06" or "2019" for a range,
/// month or year entry (with its title). <c>Ref</c> is the review screen's name for it, when it gave one.
/// </summary>
public record ImportDay(string Date, int Words, string Action, int Tags, string Preview, string Precision = "day", string? Title = null, string? Ref = null, int Photos = 0, int VoiceNotes = 0);
public record ImportResult(int Created, int Appended, int Replaced, int Skipped, int Unchanged, List<ImportDay> Days, List<string> Warnings, bool DryRun, int Photos = 0, int Templates = 0, int VoiceNotes = 0);

/// <summary>
/// Applies parsed import entries to the journal. Each is matched to an entry
/// already in the journal for the same date (and, for a range, month or year,
/// the same title), each used once: preferably one that already holds the
/// imported text, otherwise (unless the user chose to keep both as separate
/// entries) the oldest. An entry already holding the text is left as it is;
/// another match is appended to, replaced (its old text kept as a revision) or
/// skipped, as the user chose; anything unmatched becomes a new entry. A day has one entry, so its text is always
/// added to that (under its journals' hashtags) unless it's to be replaced or skipped. Ratings
/// belong to days and only fill in a day that has none. A dry run reports
/// exactly what a real run would do.
/// </summary>
public class ImportService(AppDbContext db, EntryService entries, TagService tags, SectionKeeper sections, DayCombiner combiner, PhotoService photoService, VoiceNoteService voiceService)
{
    public async Task<ImportResult> ApplyAsync(string userId, ImportParseResult parsed, ImportConflict conflict, bool dryRun)
    {
        var key = await entries.KeyAsync(userId);
        var starts = parsed.Entries.Select(e => e.Date).Distinct().ToList();
        // Entries already in the journal on the dates being imported, oldest first.
        var pool = starts.Count == 0 ? [] : (await db.Entries.AsNoTracking()
                .Where(e => e.UserId == userId && starts.Contains(e.EntryDate))
                .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync())
            .Select(e => (entry: e, title: EntryService.DecryptTitle(key, e).ToLowerInvariant(), text: entries.Decrypt(key, e))).ToList();
        // Photos: the ones each existing entry already has (by fingerprint), and each imported entry's usable ones.
        var poolIds = pool.Select(p => p.entry.Id).ToList();
        var had = (await db.EntryPhotos.AsNoTracking().Where(p => poolIds.Contains(p.EntryId)).Select(p => new { p.EntryId, p.Hash }).ToListAsync())
            .GroupBy(p => p.EntryId).ToDictionary(g => g.Key, g => g.Select(p => p.Hash).ToHashSet());
        var warnings = parsed.Warnings.ToList();
        var incomingPhotos = parsed.Entries.Select(item =>
        {
            var usable = new List<(PhotoUpload upload, string hash)>();
            foreach (var p in item.Photos ?? [])
            {
                var upload = new PhotoUpload(p.Image, p.Thumb, 0, 0);
                if (PhotoService.Problem(upload) is { } why) { warnings.Add($"{item.Period.Label}: a photo was skipped ({why.TrimEnd('.').ToLowerInvariant()})."); continue; }
                var hash = PhotoService.Fingerprint(key, p.Image);
                if (usable.All(u => u.hash != hash)) usable.Add((upload, hash));
            }
            return usable;
        }).ToList();
        // Voice notes, the same way.
        var hadVoice = (await db.EntryVoiceNotes.AsNoTracking().Where(v => poolIds.Contains(v.EntryId)).Select(v => new { v.EntryId, v.Hash }).ToListAsync())
            .GroupBy(v => v.EntryId).ToDictionary(g => g.Key, g => g.Select(v => v.Hash).ToHashSet());
        var incomingVoice = parsed.Entries.Select(item =>
        {
            var usable = new List<(VoiceUpload upload, string hash)>();
            foreach (var v in item.VoiceNotes ?? [])
            {
                var upload = new VoiceUpload(v.Audio, v.Seconds);
                if (VoiceNoteService.Problem(upload) is { } why) { warnings.Add($"{item.Period.Label}: a voice note was skipped ({why.TrimEnd('.').ToLowerInvariant()})."); continue; }
                var hash = VoiceNoteService.Fingerprint(key, v.Audio);
                if (usable.All(u => u.hash != hash)) usable.Add((upload, hash));
            }
            return usable;
        }).ToList();
        // An entry holding all of an imported entry's photos and voice notes (it has some).
        bool HasPhotos(int i, Guid entryId) =>
            incomingPhotos[i].Count + incomingVoice[i].Count > 0
            && incomingPhotos[i].All(p => had.TryGetValue(entryId, out var hs) && hs.Contains(p.hash))
            && incomingVoice[i].All(v => hadVoice.TryGetValue(entryId, out var hs) && hs.Contains(v.hash));

        // Each day's entries, as they are and as this import leaves them. Those in private journals are apart: only an imported
        // entry that names the private journal goes with them.
        var journalNames = await tags.NamesAsync(userId, key);
        var hashtags = await tags.HashtagsAsync(userId, key);
        var privateIds = journalNames.Journals.Keys.Except(hashtags.Values).ToHashSet();
        var privateOf = (await db.EntryTags.AsNoTracking().Where(t => poolIds.Contains(t.EntryId) && privateIds.Contains(t.TagId)).Select(t => new { t.EntryId, t.TagId }).ToListAsync())
            .ToLookup(t => t.EntryId, t => t.TagId);
        var onDays = pool.Where(p => p.entry.Precision == DatePrecision.Day)
            .Select(p => new DaySlot(p.entry.EntryDate, privateOf[p.entry.Id].ToHashSet()) { Entry = p.entry, Text = p.text }).ToList();
        pool.RemoveAll(p => p.entry.Precision == DatePrecision.Day);

        var rated = (await entries.MoodsAsync(userId, parsed.Entries.Where(e => e.Mood is not null).Select(e => e.Date))).Keys.ToHashSet();
        int created = 0, appended = 0, replaced = 0, skipped = 0, unchanged = 0, photosAdded = 0, voiceAdded = 0;
        var days = new List<ImportDay>();

        bool Fits(ImportedEntry item, JournalEntry e, string titleKey)
        {
            var p = item.Period;
            return e.Precision == p.Precision && e.EntryDate == p.Start && e.PeriodEnd == p.End && (p.IsDay || titleKey == EntryService.NormalizeTitle(item.Title).ToLowerInvariant());
        }
        static bool Holds(string text, string incoming) =>
            incoming.Length > 0 && (EntryService.Normalize(text) == incoming || text.Contains(incoming.Trim(), StringComparison.Ordinal));
        // First, each imported entry whose text an entry already holds is matched to it (so the order
        // of a day's entries in the file doesn't matter); the rest then take the oldest left, if any.
        var match = new (JournalEntry entry, string text, bool holds)?[parsed.Entries.Count];
        for (var i = 0; i < parsed.Entries.Count; i++)
        {
            if (parsed.Entries[i].Period.IsDay) continue;
            var incoming = EntryService.Normalize(parsed.Entries[i].Markdown);
            var at = pool.FindIndex(p => Fits(parsed.Entries[i], p.entry, p.title)
                && (Holds(p.text, incoming) || (incoming.Length == 0 && HasPhotos(i, p.entry.Id))));
            if (at < 0) continue;
            match[i] = (pool[at].entry, pool[at].text, true);
            pool.RemoveAt(at);
        }
        for (var i = 0; i < parsed.Entries.Count && conflict != ImportConflict.Separate; i++)
        {
            if (match[i] is not null || parsed.Entries[i].Period.IsDay) continue;
            var at = pool.FindIndex(p => Fits(parsed.Entries[i], p.entry, p.title));
            if (at < 0) continue;
            match[i] = (pool[at].entry, pool[at].text, false);
            pool.RemoveAt(at);
        }

        for (var n = 0; n < parsed.Entries.Count; n++)
        {
            var item = parsed.Entries[n];
            var period = item.Period;
            if (period.Start < EntryService.MinDate || period.End > EntryService.MaxDate) continue;
            var title = period.IsDay ? "" : EntryService.NormalizeTitle(item.Title);
            var incoming = EntryService.Normalize(item.Markdown);
            var mood = period.IsDay ? JournalImport.ValidMood(item.Mood) : null;
            var newRating = mood is not null && rated.Add(period.Start);
            var current = match[n]?.entry;
            var currentText = match[n]?.text ?? "";
            var holds = match[n]?.holds == true;

            DaySlot? slot = null;
            if (period.IsDay)
            {
                var privates = (item.Journals ?? []).Select(j => journalNames.FirstOrDefault(x => privateIds.Contains(x.Key) && x.Value.Equals(j.Name, StringComparison.OrdinalIgnoreCase)).Key)
                    .Where(privateIds.Contains).ToHashSet();
                var there = onDays.Where(d => d.Date == period.Start).ToList();
                bool HasMedia(DaySlot d) => d.Entry is { } x && HasPhotos(n, x.Id);
                slot = there.Find(d => incoming.Length > 0 ? DayCombiner.Holds(d.Text, incoming, hashtags) : HasMedia(d));
                holds = slot is not null;
                slot ??= there.Find(d => privates.Count > 0 ? d.Private.Overlaps(privates) : d.Private.Count == 0);
                if (slot is null) onDays.Add(slot = new DaySlot(period.Start, privates));
                current = slot.Entry;
                currentText = slot.Text;
            }
            // Text that's part of a day's entry goes with its journals by hashtag, not by ticking the whole entry.
            var part = slot is not null && currentText.Trim().Length > 0 && currentText.Trim() != incoming.Trim();

            string action;
            string? newText;
            // Photos the entry doesn't have yet (all of them, for a new entry).
            var newPhotos = incomingPhotos[n].Where(p => current is null || !had.TryGetValue(current.Id, out var hs) || !hs.Contains(p.hash)).ToList();
            var newVoice = incomingVoice[n].Where(v => current is null || !hadVoice.TryGetValue(current.Id, out var hs) || !hs.Contains(v.hash)).ToList();
            var marks = item.Starred || item.Blurred || item.Journals is { Count: > 0 } || incomingPhotos[n].Count > 0 || incomingVoice[n].Count > 0;
            var nothing = incoming.Length == 0 && item.Tags.Count == 0 && !marks && (period.IsDay || title.Length == 0 || current is not null);
            if (nothing && newRating) { action = "rated"; newText = null; appended++; }
            else if (nothing) { action = "empty"; newText = null; skipped++; }
            else if (current is null && slot is not { Touched: true } || (currentText.Length == 0 && incoming.Length > 0)) { action = "create"; newText = incoming; created++; }
            else if ((incoming.Length == 0 || holds) && newPhotos.Count + newVoice.Count > 0 && conflict != ImportConflict.Skip) { action = "photos"; newText = null; appended++; }
            else if (incoming.Length == 0 || holds) { action = "unchanged"; newText = null; unchanged++; }
            // (Two of the file's entries for one day are always both kept.)
            else if (slot is { Touched: true }) { action = "append"; newText = incoming; appended++; }
            else if (conflict == ImportConflict.Skip) { action = "skip"; newText = null; skipped++; }
            else if (conflict == ImportConflict.Replace) { action = "replace"; newText = incoming; replaced++; }
            else { action = "append"; newText = slot is not null ? incoming : currentText.TrimEnd() + "\n\n" + incoming; appended++; }
            if (action is "skip" or "unchanged" or "empty" or "rated") { newPhotos.Clear(); newVoice.Clear(); }
            photosAdded += newPhotos.Count;
            voiceAdded += newVoice.Count;

            days.Add(new ImportDay(period.Key, MarkdownText.WordCount(incoming), action, item.Tags.Count, Preview(incoming),
                item.Precision.ToString().ToLowerInvariant(), title.Length > 0 ? title : null, item.Ref, newPhotos.Count, newVoice.Count));
            if (slot is not null && action is "create" or "append" or "replace" or "photos")
            {
                if (action is "append") slot!.Text = slot.Text.TrimEnd() + "\n\n" + incoming;
                else if (action is not "photos") slot!.Text = incoming;
                slot!.Touched = true;
            }
            if (dryRun) continue;
            if (newRating) await entries.SetMoodAsync(userId, period.Start, mood, onlyIfUnrated: true);
            if (action is "empty" or "rated") continue;

            EntryRef target;
            if (slot is not null && action == "append" && current is not null)
            {
                // Its journals first, so the text can go under their hashtags.
                var ids = (await JournalTagsAsync(userId, key, item)).Select(t => t.Id).ToList();
                await db.SaveChangesAsync();
                var named = JournalSections.Named(incoming, await tags.HashtagsAsync(userId, key));
                await combiner.AddAsync(userId, current.Id, incoming, ids.Where(i => !named.Contains(i)).ToList(), "import");
                target = EntryRef.Of(current.Id);
                newText = null;
            }
            else if (current is null)
            {
                var made = await entries.CreateAsync(userId, period, title, newText, reason: "import");
                target = EntryRef.Of(made.Id);
                if (slot is not null) slot.Entry = made;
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
                await AddTagsAndSummaryAsync(userId, key, item, target, tickJournals: !part || action == "replace");
            if (newPhotos.Count > 0 && await target.In(db.Entries, userId).FirstOrDefaultAsync() is { } holder)
            {
                var last = await db.EntryPhotos.Where(p => p.EntryId == holder.Id).Select(p => (int?)p.Position).MaxAsync() ?? -1;
                photoService.Attach(key, userId, holder, newPhotos.Select(p => p.upload), last + 1);
                await db.SaveChangesAsync();
            }
            if (newVoice.Count > 0 && await target.In(db.Entries, userId).FirstOrDefaultAsync() is { } voiceHolder)
            {
                voiceService.Attach(key, userId, voiceHolder, newVoice.Select(v => v.upload));
                await db.SaveChangesAsync();
            }
            db.ChangeTracker.Clear();
        }
        // Journals this import made may be named by hashtags in entries it had already put in (or that were here before).
        if (_madeJournals) await sections.ResyncAsync(userId);
        var templatesAdded = await ImportTemplatesAsync(userId, key, parsed.Templates, dryRun);
        return new ImportResult(created, appended, replaced, skipped, unchanged, days, warnings, dryRun, photosAdded, templatesAdded, voiceAdded);
    }

    /// <summary>A day's entry (or the one this import makes, or in a dry run would make), with its text so far.</summary>
    private sealed class DaySlot(DateOnly date, HashSet<int> inPrivate)
    {
        public DateOnly Date => date;
        public HashSet<int> Private => inPrivate;
        public JournalEntry? Entry;
        public string Text = "";
        public bool Touched;
    }

    private bool _madeJournals;

    /// <summary>The journals an imported entry is in: made if missing, in the color the file gives. Saved by the caller.</summary>
    private async Task<List<Tag>> JournalTagsAsync(string userId, UserKey key, ImportedEntry item)
    {
        var journals = JournalImport.CleanJournals(item.Journals) ?? [];
        var journalTags = await tags.GetOrCreateAsync(userId, key, journals.Select(j => j.Name));
        foreach (var t in journalTags)
            if (t.Kind != TagKind.Journal)
            {
                t.Kind = TagKind.Journal;
                t.KindByUser = true;
                _madeJournals = true;
                t.Color = journals.FirstOrDefault(j => j.Name.Equals(key.Decrypt(t.NameEncrypted, Purpose.TagName), StringComparison.OrdinalIgnoreCase))?.Color
                    ?? Journals.DefaultColor;
            }
        return journalTags;
    }

    private async Task AddTagsAndSummaryAsync(string userId, UserKey key, ImportedEntry item, EntryRef target, bool tickJournals)
    {
        var entry = await target.In(db.Entries.Include(e => e.Tags).Include(e => e.Ai), userId).FirstOrDefaultAsync();
        if (entry is null) return;
        // A star is added (never removed).
        if (item.Starred) entry.Starred = true;
        // Blurring too: an import never shows what was blurred.
        if (item.Blurred) entry.Blurred = true;
        // Journals: made if missing, and the entry put in them (only its part is, when it was added to a day's entry).
        var journalTags = tickJournals ? await JournalTagsAsync(userId, key, item) : [];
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
        // The file's journals its text has no hashtags for (files list them all together) get theirs. The summary above still fits.
        if (journalTags.Count > 0)
        {
            var hashtags = await tags.HashtagsAsync(userId, key);
            var named = JournalSections.Named(entries.Decrypt(key, entry), hashtags);
            foreach (var t in entry.Tags.Where(t => t.Source == TagSource.Import && named.Contains(t.TagId))) t.Source = TagSource.Section;
            var names = await tags.NamesAsync(userId, key);
            await entries.WriteHashtagsAsync(key, entry, hashtags, id => names[id]);
            await db.SaveChangesAsync();
        }
    }

    private static string Preview(string markdown)
    {
        var plain = MarkdownText.ToPlainText(markdown).Replace('\n', ' ');
        return plain.Length <= 140 ? plain : plain[..137] + "…";
    }

    /// <summary>Adds the file's templates whose names this account doesn't have yet (up to the limit). Returns how many (would be) added.</summary>
    private async Task<int> ImportTemplatesAsync(string userId, Journal.Auth.UserKey key, List<JsonTemplate>? templates, bool dryRun)
    {
        if (templates is not { Count: > 0 }) return 0;
        var have = (await db.EntryTemplates.Where(t => t.UserId == userId).Select(t => t.NameIndex).ToListAsync()).ToHashSet();
        var added = 0;
        foreach (var t in templates)
        {
            var index = Controllers.TemplatesController.IndexOf(key, t.Name);
            if (!have.Add(index) || have.Count > Controllers.TemplatesController.MaxTemplates) continue;
            added++;
            if (dryRun) continue;
            db.EntryTemplates.Add(new EntryTemplate
            {
                UserId = userId, NameEncrypted = key.Encrypt(t.Name.Trim(), Journal.Auth.Purpose.TemplateName), NameIndex = index,
                ContentEncrypted = key.Encrypt(EntryService.Normalize(t.Content), Journal.Auth.Purpose.TemplateContent),
            });
        }
        if (!dryRun && added > 0) await db.SaveChangesAsync();
        return added;
    }
}
