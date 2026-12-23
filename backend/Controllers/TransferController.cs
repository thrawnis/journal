using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Ai;
using Journal.Services.Formats;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>Export and import of the signed-in user's own journal.</summary>
[ApiController]
[Authorize]
[Route("api")]
public class TransferController(AppDbContext db, EntryService entries, TagService tags, ImportService importer, BusyTracker busy, AuditService audit,
    IAiClient ai, AiImportJobs aiJobs, PhotoService photos, VoiceNoteService voices) : ApiControllerBase
{
    /// <summary>
    /// An entry as the import review screen shows it (and sends back, edited, as a JSON import). <c>Date</c> is the first
    /// day of its period; <c>Note</c> says why it should be checked (only part of a date, or a range of dates, was given).
    /// </summary>
    public record ParsedDay(string Date, string Content, List<string> Tags, string? Summary, int Words, string Precision, string? Title, string? Note,
        bool Starred = false, int? Mood = null, List<JournalRef>? Journals = null, string? End = null, List<string>? Photos = null, bool Blurred = false,
        List<JsonVoiceNote>? VoiceNotes = null);
    private static List<ParsedDay> Days(IEnumerable<ImportedEntry> entries) => entries
        .Select(e => new ParsedDay(e.Date.ToString("yyyy-MM-dd"), EntryService.Normalize(e.Markdown), e.Tags, e.Summary, MarkdownText.WordCount(e.Markdown),
            e.Precision.ToString().ToLowerInvariant(), e.Title, e.Note, e.Starred, e.Mood, e.Journals,
            e.Period.Precision == DatePrecision.Range ? e.Period.End.ToString("yyyy-MM-dd") : null,
            e.Photos is { Count: > 0 } ps ? ps.Select(p => new ExportPhoto(p.Image, PhotoService.Sniff(p.Image) ?? "image/jpeg").DataUrl).ToList() : null, e.Blurred,
            e.VoiceNotes is { Count: > 0 } vs ? vs.Select(v => new JsonVoiceNote(new ExportVoiceNote(v.Audio, VoiceNoteService.Sniff(v.Audio)!).DataUrl, v.Seconds > 0 ? v.Seconds : null)).ToList() : null))
        .ToList();

    /// <summary>An example file in the structure the importer reads.</summary>
    [HttpGet("import/template")]
    public IActionResult Template([FromQuery] string format = "md") =>
        ImportTemplate.Make(format) is { } t ? File(t.bytes, t.contentType, t.fileName) : Problem400("Choose md, docx, txt or json.");

    private static async Task<MemoryStream> BufferAsync(IFormFile file)
    {
        var buffer = new MemoryStream();
        await using var stream = file.OpenReadStream();
        await stream.CopyToAsync(buffer);
        buffer.Position = 0;
        return buffer;
    }

    /// <summary>Reads a file into days for the review screen. Changes nothing.</summary>
    [HttpPost("import/parse")]
    [RequestSizeLimit(250_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 250_000_000)]
    public async Task<IActionResult> Parse([FromForm] IFormFile file, [FromForm] string? defaultDate = null)
    {
        if (file is null || file.Length == 0) return Problem400("Choose a file to import.");
        DateOnly? fallback = null;
        if (!string.IsNullOrEmpty(defaultDate)) { if (!EntriesController.TryDate(defaultDate, out var d)) return Problem400("Dates look like 2026-12-02."); fallback = d; }
        using var _ = busy.Import();
        try
        {
            using var buffer = await BufferAsync(file);
            var parsed = JournalImport.Parse(file.FileName, buffer, fallback);
            return Ok(new { days = Days(parsed.Entries), warnings = parsed.Warnings, undated = (string?)null, templates = parsed.Templates });
        }
        catch (ImportFormatException ex) { return Problem400(ex.Message); }
    }

    /// <summary>
    /// Starts the AI reading a loosely structured document (Word, Markdown or text) to find its days.
    /// Only for people who turned AI on; the document's text goes to the server's AI service.
    /// </summary>
    [HttpPost("import/ai")]
    [EnableRateLimiting("ai")]
    [RequestSizeLimit(30_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 30_000_000)]
    public async Task<IActionResult> AiStart([FromForm] IFormFile file, [FromForm] int? year = null)
    {
        if (!ai.IsConfigured) return StatusCode(503, new { message = "AI isn't set up on this server." });
        if (!await db.Users.AnyAsync(u => u.Id == UserId && u.AiEnabled))
            return StatusCode(403, new { message = "AI is turned off for your account. Turn it on in Settings → AI to use it for imports." });
        if (file is null || file.Length == 0) return Problem400("Choose a file to import.");
        if (year is not null && (year < 1800 || year > 2299)) return Problem400("That year doesn't look right.");
        string text;
        try
        {
            using var buffer = await BufferAsync(file);
            text = Path.GetExtension(file.FileName).ToLowerInvariant() switch
            {
                ".docx" => DocxReader.ToMarkdown(buffer),
                ".md" or ".markdown" or ".txt" or ".text" => await new StreamReader(buffer, System.Text.Encoding.UTF8, true).ReadToEndAsync(),
                _ => throw new ImportFormatException("The AI can read Word (.docx), Markdown (.md) and text (.txt) files. Zip and JSON files are already structured: import them directly."),
            };
        }
        catch (ImportFormatException ex) { return Problem400(ex.Message); }
        catch (Exception ex) when (ex is InvalidDataException or System.IO.FileFormatException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException or System.Xml.XmlException)
        {
            return Problem400("That file couldn't be read as a Word document.");
        }
        if (text.Length > AiImportStructurer.MaxChars)
            return Problem400($"That document is too long for the AI to sort out in one go (over {AiImportStructurer.MaxChars:N0} characters). Split it into smaller files.");
        if (text.Trim().Length == 0) return Problem400("That document has no text in it.");
        var job = aiJobs.Start(UserId, text, year);
        await audit.LogAsync(UserId, "AI_IMPORT", Path.GetExtension(file.FileName));
        return Ok(new { id = job.Id });
    }

    /// <summary>How the AI reading is going; once finished, returns the days (once) and forgets them.</summary>
    [HttpGet("import/ai/{id:guid}")]
    public IActionResult AiStatus(Guid id)
    {
        var job = aiJobs.Get(UserId, id);
        if (job is null) return NotFound(new { message = "That AI import isn't running any more. Please start again." });
        if (!job.Finished) return Ok(new { status = "running", done = job.Done, total = job.Total });
        aiJobs.Remove(job);
        if (job.Error is not null) return Ok(new { status = "failed", error = job.Error });
        var r = job.Result!;
        return Ok(new { status = "done", days = Days(r.Entries), warnings = r.Warnings, undated = r.Undated });
    }

    [HttpDelete("import/ai/{id:guid}")]
    public IActionResult AiCancel(Guid id)
    {
        if (aiJobs.Get(UserId, id) is { } job) aiJobs.Remove(job);
        return NoContent();
    }

    [HttpGet("export")]
    [EnableRateLimiting("export")]
    public async Task<IActionResult> Export([FromQuery] string format = "md", [FromQuery] string? from = null, [FromQuery] string? to = null,
        [FromQuery(Name = "tags")] bool includeTags = true, [FromQuery] bool summaries = true, [FromQuery] int? journal = null)
    {
        format = format.ToLowerInvariant() switch { "markdown" => "md", "word" => "docx", var f => f };
        if (format is not ("md" or "txt" or "docx" or "zip" or "json")) return Problem400("Choose md, txt, docx, zip or json.");
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai)
            .Where(e => e.UserId == UserId && (e.ContentEncrypted != "" || e.Starred || e.Photos.Any() || e.VoiceNotes.Any() || (e.Precision != DatePrecision.Day && (e.TitleEncrypted != "" || e.Tags.Any()))));
        // Range, month and year entries are included in any date range they overlap.
        DateOnly? fromDate = null, toDate = null;
        if (!string.IsNullOrEmpty(from)) { if (!EntriesController.TryDate(from, out var f)) return Problem400("Dates look like 2026-12-02."); q = q.Where(e => e.PeriodEnd >= f); fromDate = f; }
        if (!string.IsNullOrEmpty(to)) { if (!EntriesController.TryDate(to, out var t)) return Problem400("Dates look like 2026-12-02."); q = q.Where(e => e.EntryDate <= t); toDate = t; }
        if (journal is not null) q = q.Where(e => e.Tags.Any(t => t.TagId == journal));   // one journal's entries (the printable book)
        var list = await q.OrderBy(e => e.EntryDate).ThenByDescending(Period.RankOf).ThenBy(e => e.CreatedAt).ToListAsync();
        var key = await entries.KeyAsync(UserId);
        var names = await tags.NamesAsync(UserId, key);
        // Photos go in every format but plain text, which can't hold pictures and only says how many there were.
        var ids = list.Select(e => e.Id).ToList();
        var pictures = format == "txt"
            ? (await db.EntryPhotos.AsNoTracking().Where(p => p.UserId == UserId && ids.Contains(p.EntryId)).Select(p => p.EntryId).ToListAsync())
                .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Select(_ => new ExportPhoto([], "image/jpeg")).ToList())
            : await photos.PicturesAsync(UserId, key, ids);
        // Recordings go in Markdown, the zip and JSON; plain text and Word only say how many there were.
        var recordings = format is "txt" or "docx"
            ? (await db.EntryVoiceNotes.AsNoTracking().Where(v => v.UserId == UserId && ids.Contains(v.EntryId)).Select(v => v.EntryId).ToListAsync())
                .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Select(_ => new ExportVoiceNote([], "audio/webm")).ToList())
            : await voices.RecordingsAsync(UserId, key, ids);
        // Journals are listed apart from tags (and always exported: they're how the journal is organized).
        var items = list.Select(e => new ExportEntry(e.EntryDate, entries.Decrypt(key, e),
            e.Tags.Where(t => !names.Journals.ContainsKey(t.TagId)).Select(t => names.GetValueOrDefault(t.TagId)).OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            EntryService.CurrentSummary(key, e, e.Ai), e.CreatedAt, e.UpdatedAt,
            e.Precision, e.Precision == DatePrecision.Day ? null : EntryService.DecryptTitle(key, e), e.Starred, null,
            e.Tags.Where(t => names.Journals.ContainsKey(t.TagId)).Select(t => new JournalRef(names[t.TagId], names.Journals[t.TagId]))
                .OrderBy(j => j.Name, StringComparer.OrdinalIgnoreCase).ToList(), e.PeriodEnd, pictures.GetValueOrDefault(e.Id), e.Blurred, recordings.GetValueOrDefault(e.Id))).ToList();
        var days = journal is null ? null : items.Where(x => x.Precision == DatePrecision.Day).Select(x => x.Date).ToHashSet();
        items = WithRatings(items, (await entries.MoodsAsync(UserId)).Where(m => (fromDate is null || m.Key >= fromDate) && (toDate is null || m.Key <= toDate)
            && (days is null || days.Contains(m.Key))));   // with a journal, only its days' ratings
        var options = new ExportOptions(includeTags, summaries);
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd");
        await audit.LogAsync(UserId, "EXPORT", $"{format}, {items.Count} entries");
        Response.Headers.CacheControl = "no-store";
        return format switch
        {
            "md" => File(System.Text.Encoding.UTF8.GetBytes(JournalExport.Markdown(items, options)), "text/markdown; charset=utf-8", $"journal-{stamp}.md"),
            "txt" => File(System.Text.Encoding.UTF8.GetBytes(JournalExport.PlainText(items, options)), "text/plain; charset=utf-8", $"journal-{stamp}.txt"),
            "docx" => File(JournalExport.Docx(items, options), "application/vnd.openxmlformats-officedocument.wordprocessingml.document", $"journal-{stamp}.docx"),
            "zip" => File(JournalExport.Zip(items, options), "application/zip", $"journal-{stamp}.zip"),
            _ => File(JournalExport.Json(items, options, await TemplatesAsync(key)), "application/json", $"journal-{stamp}.json"),
        };
    }

    private async Task<List<JsonTemplate>> TemplatesAsync(Journal.Auth.UserKey key) =>
        (await db.EntryTemplates.AsNoTracking().Where(t => t.UserId == UserId).ToListAsync())
            .Select(t => new JsonTemplate(key.Decrypt(t.NameEncrypted, Journal.Auth.Purpose.TemplateName), key.Decrypt(t.ContentEncrypted, Journal.Auth.Purpose.TemplateContent)))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Ratings belong to days: each goes on the first exported entry of its day, and a rated day
    /// with nothing else exported gets an empty entry holding just the rating, so it imports back.
    /// </summary>
    public static List<ExportEntry> WithRatings(List<ExportEntry> items, IEnumerable<KeyValuePair<DateOnly, int>> moods)
    {
        var result = items.ToList();
        foreach (var (date, mood) in moods)
        {
            var at = result.FindIndex(x => x.Precision == DatePrecision.Day && x.Date == date);
            if (at >= 0) result[at] = result[at] with { Mood = mood };
            else result.Add(new ExportEntry(date, "", [], null, DateTime.UtcNow, DateTime.UtcNow, Mood: mood));
        }
        return result.OrderBy(x => x.Date).ThenByDescending(x => Period.Rank(x.Precision)).ToList();   // stable: made order within a date
    }

    /// <summary>Import a file. preview=true reports what would happen without changing anything.</summary>
    [HttpPost("import")]
    [SeesPrivateJournals]   // matched against every entry, so nothing in a hidden private journal is imported twice
    [RequestSizeLimit(250_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 250_000_000)]
    public async Task<IActionResult> Import([FromForm] IFormFile file, [FromForm] string conflict = "append",
        [FromForm] bool preview = true, [FromForm] string? defaultDate = null)
    {
        if (file is null || file.Length == 0) return Problem400("Choose a file to import.");
        DateOnly? fallback = null;
        if (!string.IsNullOrEmpty(defaultDate)) { if (!EntriesController.TryDate(defaultDate, out var d)) return Problem400("Dates look like 2026-12-02."); fallback = d; }
        var mode = conflict.ToLowerInvariant() switch
        {
            "replace" => ImportConflict.Replace, "skip" => ImportConflict.Skip, "separate" => ImportConflict.Separate, _ => ImportConflict.Append,
        };

        using var _ = busy.Import();
        ImportParseResult parsed;
        try
        {
            await using var stream = file.OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            buffer.Position = 0;
            parsed = JournalImport.Parse(file.FileName, buffer, fallback);
        }
        catch (ImportFormatException ex) { return Problem400(ex.Message); }
        if (parsed.Entries.Count == 0 && parsed.Templates is not { Count: > 0 }) return Problem400("Nothing to import was found in that file." + (parsed.Warnings.Count > 0 ? " " + parsed.Warnings[0] : ""));

        var result = await importer.ApplyAsync(UserId, parsed, mode, preview);
        if (!preview) await audit.LogAsync(UserId, "IMPORT", $"{result.Created} new, {result.Appended} added to, {result.Replaced} replaced"
            + (result.Templates > 0 ? $", {result.Templates} templates" : ""));
        return Ok(result);
    }
}
