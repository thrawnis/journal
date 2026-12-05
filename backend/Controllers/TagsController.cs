using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

public record RenameTagRequest(string Name);
public record MergeTagRequest(int IntoId);

[ApiController]
[Authorize]
[Route("api/tags")]
public class TagsController(AppDbContext db, EntryService entries, TagService tags) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var key = await entries.KeyAsync(UserId);
        var names = await tags.NamesAsync(UserId, key);
        var counts = await db.EntryTags.AsNoTracking().Where(t => t.Entry.UserId == UserId && t.Entry.DeletedAt == null)
            .GroupBy(t => t.TagId).Select(g => new { id = g.Key, count = g.Count(), ai = g.Count(x => x.Source == TagSource.Ai) })
            .ToDictionaryAsync(x => x.id);
        return Ok(names.Select(n => new
        {
            id = n.Key, name = n.Value,
            count = counts.GetValueOrDefault(n.Key)?.count ?? 0,
            aiCount = counts.GetValueOrDefault(n.Key)?.ai ?? 0,
        }).OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Rename(int id, RenameTagRequest request)
    {
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == UserId);
        if (tag is null) return NotFound();
        var name = TagService.Normalize(request.Name);
        if (name.Length == 0) return Problem400("Tag names can't be empty.");
        var key = await entries.KeyAsync(UserId);
        var index = TagService.IndexOf(key, name);
        if (index != tag.NameIndex && await db.Tags.AnyAsync(t => t.UserId == UserId && t.NameIndex == index))
            return Conflict(new { message = $"A tag named \"{name}\" already exists. Merge them instead." });
        tag.NameEncrypted = key.Encrypt(name, Purpose.TagName);
        tag.NameIndex = index;
        await db.SaveChangesAsync();
        return Ok(new { id, name });
    }

    /// <summary>Moves every use of this tag onto another, then deletes it.</summary>
    [HttpPost("{id:int}/merge")]
    public async Task<IActionResult> Merge(int id, MergeTagRequest request)
    {
        if (id == request.IntoId) return Problem400("Choose a different tag to merge into.");
        var from = await db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == UserId);
        var into = await db.Tags.FirstOrDefaultAsync(t => t.Id == request.IntoId && t.UserId == UserId);
        if (from is null || into is null) return NotFound();
        var uses = await db.EntryTags.Where(t => t.TagId == id).ToListAsync();
        var already = await db.EntryTags.Where(t => t.TagId == into.Id).Select(t => t.EntryId).ToListAsync();
        foreach (var u in uses)
        {
            db.EntryTags.Remove(u);
            if (!already.Contains(u.EntryId)) db.EntryTags.Add(new EntryTag { EntryId = u.EntryId, TagId = into.Id, Source = u.Source });
        }
        await db.SaveChangesAsync();
        db.Tags.Remove(from);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var n = await db.Tags.Where(t => t.Id == id && t.UserId == UserId).ExecuteDeleteAsync();
        return n == 0 ? NotFound() : NoContent();
    }
}
