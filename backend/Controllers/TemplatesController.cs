using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>
/// The person's own writing templates (the built-in ones live in the app: <see cref="BuiltIns"/> lists their names
/// so one can be the default). Names and text are encrypted with the account's key.
/// </summary>
[Authorize]
[ApiController]
[Route("api/templates")]
public class TemplatesController(AppDbContext db, EntryService entries) : ApiControllerBase
{
    /// <summary>The app's own templates (frontend <c>utils/templates.ts</c>), by name.</summary>
    public static readonly HashSet<string> BuiltIns = ["daily-review", "gratitude", "three-good-things", "morning-pages", "weekly-review", "trip-day"];
    public const int MaxTemplates = 50, MaxName = 80, MaxContent = 20_000;

    public record TemplateDto(Guid Id, string Name, string Content);
    public record TemplateRequest(string? Name, string? Content);

    public static string IndexOf(UserKey key, string name) => key.Hash("template:" + name.Trim().ToLowerInvariant());

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var key = await entries.KeyAsync(UserId);
        var rows = await db.EntryTemplates.AsNoTracking().Where(t => t.UserId == UserId).ToListAsync();
        return Ok(rows.Select(t => Dto(key, t)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase));
    }

    [HttpPost]
    public async Task<IActionResult> Create(TemplateRequest r)
    {
        if (Check(r) is { } bad) return bad;
        if (await db.EntryTemplates.CountAsync(t => t.UserId == UserId) >= MaxTemplates) return Problem400($"You can keep up to {MaxTemplates} templates.");
        var key = await entries.KeyAsync(UserId);
        var name = r.Name!.Trim();
        var index = IndexOf(key, name);
        if (await db.EntryTemplates.AnyAsync(t => t.UserId == UserId && t.NameIndex == index)) return Taken(name);
        var t = new EntryTemplate
        {
            UserId = UserId, NameEncrypted = key.Encrypt(name, Purpose.TemplateName), NameIndex = index,
            ContentEncrypted = key.Encrypt(Content(r), Purpose.TemplateContent),
        };
        db.EntryTemplates.Add(t);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Taken(name); }
        return Ok(Dto(key, t));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, TemplateRequest r)
    {
        if (Check(r) is { } bad) return bad;
        var t = await db.EntryTemplates.FirstOrDefaultAsync(x => x.Id == id && x.UserId == UserId);
        if (t is null) return NotFound();
        var key = await entries.KeyAsync(UserId);
        var name = r.Name!.Trim();
        var index = IndexOf(key, name);
        if (index != t.NameIndex && await db.EntryTemplates.AnyAsync(x => x.UserId == UserId && x.NameIndex == index)) return Taken(name);
        t.NameEncrypted = key.Encrypt(name, Purpose.TemplateName);
        t.NameIndex = index;
        t.ContentEncrypted = key.Encrypt(Content(r), Purpose.TemplateContent);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Taken(name); }
        return Ok(Dto(key, t));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var t = await db.EntryTemplates.FirstOrDefaultAsync(x => x.Id == id && x.UserId == UserId);
        if (t is null) return NotFound();
        db.EntryTemplates.Remove(t);
        var idText = id.ToString();
        await db.Users.Where(u => u.Id == UserId && u.DefaultTemplate == idText).ExecuteUpdateAsync(s => s.SetProperty(u => u.DefaultTemplate, (string?)null));
        await db.SaveChangesAsync();
        return NoContent();
    }

    private IActionResult? Check(TemplateRequest r)
    {
        var name = r.Name?.Trim() ?? "";
        if (name.Length == 0) return Problem400("Give the template a name.");
        if (name.Length > MaxName) return Problem400($"Keep the name under {MaxName} characters.");
        if ((r.Content ?? "").Length > MaxContent) return Problem400("That template is too long.");
        return null;
    }
    private static string Content(TemplateRequest r) => EntryService.Normalize(r.Content ?? "");
    private IActionResult Taken(string name) => Conflict(new { message = $"A template named \"{name}\" already exists." });
    private static TemplateDto Dto(UserKey key, EntryTemplate t) =>
        new(t.Id, key.Decrypt(t.NameEncrypted, Purpose.TemplateName), key.Decrypt(t.ContentEncrypted, Purpose.TemplateContent));
}
