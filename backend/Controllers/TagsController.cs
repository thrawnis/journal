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
public record NewJournalRequest(string Name, string? Color);
public record TagColorRequest(string Color);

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
        var kinds = await db.Tags.AsNoTracking().Where(t => t.UserId == UserId).ToDictionaryAsync(t => t.Id, t => new { t.Kind, t.Color, t.Private, t.ReminderDays });
        var defaultJournal = await db.Users.Where(u => u.Id == UserId).Select(u => u.DefaultJournalId).FirstOrDefaultAsync();
        var counts = await db.EntryTags.AsNoTracking().Where(t => t.Entry.UserId == UserId && t.Entry.DeletedAt == null)
            .GroupBy(t => t.TagId).Select(g => new { id = g.Key, count = g.Count(), ai = g.Count(x => x.Source == TagSource.Ai) })
            .ToDictionaryAsync(x => x.id);
        return Ok(names.Select(n => new
        {
            id = n.Key, name = n.Value,
            count = counts.GetValueOrDefault(n.Key)?.count ?? 0,
            aiCount = counts.GetValueOrDefault(n.Key)?.ai ?? 0,
            kind = KindName(kinds.GetValueOrDefault(n.Key)?.Kind ?? TagKind.Topic),
            color = kinds.GetValueOrDefault(n.Key)?.Kind == TagKind.Journal ? kinds[n.Key].Color ?? Journals.DefaultColor : null,
            // Journals only: their settings.
            @private = kinds.GetValueOrDefault(n.Key) is { Kind: TagKind.Journal, Private: true } ? true : (bool?)null,
            reminderDays = kinds.GetValueOrDefault(n.Key) is { Kind: TagKind.Journal } j ? j.ReminderDays : null,
            isDefault = kinds.GetValueOrDefault(n.Key)?.Kind == TagKind.Journal && n.Key == defaultJournal ? true : (bool?)null,
        }).OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase));
    }

    private static string KindName(TagKind k) => k.ToString().ToLowerInvariant();

    /// <summary>A private journal that's hidden on this sign-in: it can't be deleted, merged away or turned into a tag (which would show its entries).</summary>
    private bool Hidden(Tag t) => db.HiddenJournalIds.Contains(t.Id);
    private IActionResult HiddenProblem() => StatusCode(403, new { message = "Show your private journals first." });

    /// <summary>
    /// People &amp; places: tags marked as a person or a place, with how many entries have them and
    /// the first and last of those entries (trashed ones don't count; tags no entry uses aren't listed).
    /// </summary>
    [HttpGet("people")]
    public async Task<IActionResult> People()
    {
        var marked = await db.Tags.AsNoTracking().Where(t => t.UserId == UserId && (t.Kind == TagKind.Person || t.Kind == TagKind.Place)).ToListAsync();
        if (marked.Count == 0) return Ok(Array.Empty<object>());
        var ids = marked.Select(t => t.Id).ToList();
        var uses = await db.EntryTags.AsNoTracking().Where(t => ids.Contains(t.TagId) && t.Entry.UserId == UserId && t.Entry.DeletedAt == null)
            .Select(t => new { t.TagId, t.Entry.EntryDate, t.Entry.Precision, t.Entry.PeriodEnd }).ToListAsync();
        var key = await entries.KeyAsync(UserId);
        return Ok(marked.Select(t =>
        {
            var mine = uses.Where(u => u.TagId == t.Id).OrderBy(u => u.EntryDate).ThenBy(u => Period.Rank(u.Precision)).ToList();
            if (mine.Count == 0) return null;
            string Of(DateOnly d, DatePrecision p, DateOnly end) => new Period(d, p, p == DatePrecision.Range ? end : null).Key;
            return new
            {
                id = t.Id, name = key.Decrypt(t.NameEncrypted, Purpose.TagName), kind = KindName(t.Kind), byUser = t.KindByUser,
                count = mine.Count, first = Of(mine[0].EntryDate, mine[0].Precision, mine[0].PeriodEnd), last = Of(mine[^1].EntryDate, mine[^1].Precision, mine[^1].PeriodEnd),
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
        if (Hidden(tag)) return HiddenProblem();
        tag.Kind = kind;
        tag.KindByUser = true;
        tag.Color = kind == TagKind.Journal ? tag.Color ?? Journals.DefaultColor : null;
        if (kind != TagKind.Journal) (tag.Private, tag.ReminderDays, tag.ReminderSince, tag.ReminderSentOn) = (false, null, null, null);
        await db.SaveChangesAsync();
        return Ok(new { id, kind = KindName(kind) });
    }

    /// <summary>
    /// A new journal (a tag of its own kind, with a color). A tag that already has the name becomes the journal,
    /// so its entries are in it at once.
    /// </summary>
    [HttpPost("journals")]
    public async Task<IActionResult> NewJournal(NewJournalRequest request)
    {
        var name = TagService.Normalize(request.Name);
        if (name.Length == 0) return Problem400("Give the journal a name.");
        if (request.Color is not null && Journals.ValidColor(request.Color) is null) return Problem400("Choose one of the colors.");
        var key = await entries.KeyAsync(UserId);
        var tag = (await tags.GetOrCreateAsync(UserId, key, [name]))[0];
        if (tag.Kind == TagKind.Journal) return Conflict(new { message = $"There's already a journal called \"{name}\"." });
        tag.Kind = TagKind.Journal;
        tag.KindByUser = true;
        tag.Color = Journals.ValidColor(request.Color) ?? Journals.DefaultColor;
        await db.SaveChangesAsync();
        return Ok(new { id = tag.Id, name = key.Decrypt(tag.NameEncrypted, Purpose.TagName), kind = "journal", color = tag.Color });
    }

    [HttpPut("{id:int}/color")]
    public async Task<IActionResult> SetColor(int id, TagColorRequest request)
    {
        var color = Journals.ValidColor(request.Color);
        if (color is null) return Problem400("Choose one of the colors.");
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == UserId);
        if (tag is null) return NotFound();
        if (tag.Kind != TagKind.Journal) return Problem400("Only journals have a color.");
        tag.Color = color;
        await db.SaveChangesAsync();
        return Ok(new { id, color });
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
        if (Hidden(from)) return HiddenProblem();
        if (into.Kind == TagKind.Topic && !into.KindByUser && from.Kind != TagKind.Topic)
            (into.Kind, into.KindByUser, into.Color, into.Private, into.ReminderDays, into.ReminderSince) = (from.Kind, from.KindByUser, from.Color, from.Private, from.ReminderDays, from.ReminderSince);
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
        var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.UserId == UserId);
        if (tag is null) return NotFound();
        if (Hidden(tag)) return HiddenProblem();
        await db.Tags.Where(t => t.Id == id && t.UserId == UserId).ExecuteDeleteAsync();
        return NoContent();
    }
}
