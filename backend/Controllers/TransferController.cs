using Journal.Data;
using Journal.Models;
using Journal.Services;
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
public class TransferController(AppDbContext db, EntryService entries, TagService tags, ImportService importer, BusyTracker busy, AuditService audit) : ApiControllerBase
{
    [HttpGet("export")]
    [EnableRateLimiting("export")]
    public async Task<IActionResult> Export([FromQuery] string format = "md", [FromQuery] string? from = null, [FromQuery] string? to = null,
        [FromQuery(Name = "tags")] bool includeTags = true, [FromQuery] bool summaries = false)
    {
        format = format.ToLowerInvariant() switch { "markdown" => "md", "word" => "docx", var f => f };
        if (format is not ("md" or "txt" or "docx" or "zip" or "json")) return Problem400("Choose md, txt, docx, zip or json.");
        var q = db.Entries.AsNoTracking().Include(e => e.Tags).Include(e => e.Ai).Where(e => e.UserId == UserId && e.ContentEncrypted != "");
        if (!string.IsNullOrEmpty(from)) { if (!EntriesController.TryDate(from, out var f)) return Problem400("Dates look like 2026-12-02."); q = q.Where(e => e.EntryDate >= f); }
        if (!string.IsNullOrEmpty(to)) { if (!EntriesController.TryDate(to, out var t)) return Problem400("Dates look like 2026-12-02."); q = q.Where(e => e.EntryDate <= t); }
        var list = await q.OrderBy(e => e.EntryDate).ToListAsync();
        var key = await entries.KeyAsync(UserId);
        var names = await tags.NamesAsync(UserId, key);
        var items = list.Select(e => new ExportEntry(e.EntryDate, entries.Decrypt(key, e),
            e.Tags.Select(t => names.GetValueOrDefault(t.TagId)).OfType<string>().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            key.DecryptOrNull(e.Ai?.SummaryEncrypted, Journal.Auth.Purpose.Summary), e.CreatedAt, e.UpdatedAt)).ToList();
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
            _ => File(JournalExport.Json(items, options), "application/json", $"journal-{stamp}.json"),
        };
    }

    /// <summary>Import a file. preview=true reports what would happen without changing anything.</summary>
    [HttpPost("import")]
    [RequestSizeLimit(60_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 60_000_000)]
    public async Task<IActionResult> Import([FromForm] IFormFile file, [FromForm] string conflict = "append",
        [FromForm] bool preview = true, [FromForm] string? defaultDate = null)
    {
        if (file is null || file.Length == 0) return Problem400("Choose a file to import.");
        DateOnly? fallback = null;
        if (!string.IsNullOrEmpty(defaultDate)) { if (!EntriesController.TryDate(defaultDate, out var d)) return Problem400("Dates look like 2026-12-02."); fallback = d; }
        var mode = conflict.ToLowerInvariant() switch { "replace" => ImportConflict.Replace, "skip" => ImportConflict.Skip, _ => ImportConflict.Append };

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
        if (parsed.Entries.Count == 0) return Problem400("Nothing to import was found in that file." + (parsed.Warnings.Count > 0 ? " " + parsed.Warnings[0] : ""));

        var result = await importer.ApplyAsync(UserId, parsed, mode, preview);
        if (!preview) await audit.LogAsync(UserId, "IMPORT", $"{result.Created} new, {result.Appended} added to, {result.Replaced} replaced");
        return Ok(result);
    }
}
