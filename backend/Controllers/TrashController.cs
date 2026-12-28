using Journal.Services;
using Journal.Services.Formats;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>Deleted entries, kept for <see cref="Trash.KeepDays"/> days: listed, restored, or deleted for good.</summary>
[ApiController]
[Authorize]
[Route("api/trash")]
public class TrashController(Trash trash, EntryService entries, TagService tags, AuditService audit) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var key = await entries.KeyAsync(UserId);
        var list = await trash.Of(UserId).AsNoTracking().OrderByDescending(e => e.DeletedAt).Take(1000).ToListAsync();
        var hashtags = await tags.HashtagsAsync(UserId, key);
        return Ok(list.Select(e =>
        {
            var md = entries.Decrypt(key, e);
            var plain = Blur.StripMarks(MarkdownText.ToPlainText(JournalSections.WithoutHashtags(md, hashtags))).Trim();
            return new
            {
                id = e.Id,
                date = e.EntryDate.ToString("yyyy-MM-dd"),
                precision = e.Precision.ToString().ToLowerInvariant(),
                period = Period.Of(e).Key,
                title = e.Precision == Models.DatePrecision.Day ? null : EntryService.DecryptTitle(key, e),
                preview = plain.Length > 200 ? plain[..200] + "…" : plain,
                wordCount = e.WordCount,
                blurred = Blur.Shows(e, md),
                deletedAt = e.DeletedAt,
                removedAt = e.DeletedAt!.Value.AddDays(Trash.KeepDays),
            };
        }));
    }

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id)
    {
        Trash.RestoreResult? r;
        try { r = await trash.RestoreAsync(UserId, id); }
        catch (InvalidOperationException) { return Conflict(new { message = "That day changed while it was being restored. Try again." }); }
        catch (ArgumentException) { return Problem400("That day has another entry now, and together they're too long for one."); }
        if (r is null) return NotFound();
        await audit.LogAsync(UserId, "ENTRY_RESTORED");
        var key = await entries.KeyAsync(UserId);
        var ai = await entries.AiDataAsync(r.Entry.Id);
        return Ok(new { entry = entries.ToDto(key, r.Entry, r.Entry.Tags, await tags.NamesAsync(UserId, key), ai), merged = r.Merged });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteForever(Guid id)
    {
        if (await trash.DeleteForeverAsync(UserId, id) == 0) return NotFound();
        await audit.LogAsync(UserId, "ENTRY_DELETED");
        return NoContent();
    }

    /// <summary>Empties the Trash.</summary>
    [HttpDelete]
    public async Task<IActionResult> Empty()
    {
        var n = await trash.DeleteForeverAsync(UserId);
        if (n > 0) await audit.LogAsync(UserId, "TRASH_EMPTIED", n.ToString());
        return Ok(new { deleted = n });
    }
}
