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
public record TagKindRequest(string Kind);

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
        var kinds = await db.Tags.AsNoTracking().Where(t => t.UserId == UserId).ToDictionaryAsync(t => t.Id, t => t.Kind);
        var counts = await db.EntryTags.AsNoTracking().Where(t => t.Entry.UserId == UserId && t.Entry.DeletedAt == null)
            .GroupBy(t => t.TagId).Select(g => new { id = g.Key, count = g.Count(), ai = g.Count(x => x.Source == TagSource.Ai) })
            .ToDictionaryAsync(x => x.id);
        return Ok(names.Select(n => new
        {
            id = n.Key, name = n.Value,
            count = counts.GetValueOrDefault(n.Key)?.count ?? 0,
            aiCount = counts.GetValueOrDefault(n.Key)?.ai ?? 0,
            kind = KindName(kinds.GetValueOrDefault(n.Key)),
        }).OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase));
    }

    private static string KindName(TagKind k) => k.ToString().ToLowerInvariant();

    /// <summary>
    /// People &amp; places: tags marked as a person or a place, with how many entries have them and
    /// the first and last of those entries (trashed ones don't count; tags no entry uses aren't listed).
    /// </summary>
    [HttpGet("people")]
    public async Task<IActionResult> People()
    {
        var marked = await db.Tags.AsNoTracking().Where(t => t.UserId == UserId && t.Kind != TagKind.Topic).ToListAsync();
        if (marked.Count == 0) return Ok(Array.Empty<object>());
        var ids = marked.Select(t => t.Id).ToList();
        var uses = await db.EntryTags.AsNoTracking().Where(t => ids.Contains(t.TagId) && t.Entry.UserId == UserId && t.Entry.DeletedAt == null)
            .Select(t => new { t.TagId, t.Entry.EntryDate, t.Entry.Precision }).ToListAsync();
        var key = await entries.KeyAsync(UserId);
        return Ok(marked.Select(t =>
        {
            var mine = uses.Where(u => u.TagId == t.Id).OrderBy(u => u.EntryDate).ThenBy(u => u.Precision).ToList();
            if (mine.Count == 0) return null;
            string Of(DateOnly d, DatePrecision p) => new Period(d, p).Key;
            return new
            {
                id = t.Id, name = key.Decrypt(t.NameEncrypted, Purpose.TagName), kind = KindName(t.Kind), byUser = t.KindByUser,
                count = mine.Count, first = Of(mine[0].EntryDate, mine[0].Precision), last = Of(mine[^1].EntryDate, mine[^1].Precision),
            };
        }).Where(x => x is not null).OrderByDescending(x => x!.count).ThenBy(x => x!.name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Marks a tag as a person, a place or neither ("topic"). The AI never changes it after this.</summary>
    [HttpPut("{id:int}/kind")]
    public async Task<IActionResult> SetKind(int id, TagKindRequest request)
    {
        if (!Enum.TryParse<TagKind>(request.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind) || int.TryParse(request.Kind, out _))
            return Problem400("Choose person, place or topic.");
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == UserId);
        if (tag is null) return NotFound();
        tag.Kind = kind;
        tag.KindByUser = true;
        await db.SaveChangesAsync();
        return Ok(new { id, kind = KindName(kind) });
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
        if (into.Kind == TagKind.Topic && !into.KindByUser && from.Kind != TagKind.Topic) (into.Kind, into.KindByUser) = (from.Kind, from.KindByUser);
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
