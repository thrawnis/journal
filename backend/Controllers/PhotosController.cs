using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Journal.Controllers;

public record PhotoOrderRequest(List<Guid>? Ids);

/// <summary>
/// Photos in entries' galleries. Pictures come already made small by the browser (with a preview), and are
/// kept encrypted with the user's key; they're only ever sent back to their owner, never cached.
/// </summary>
[ApiController]
[Authorize]
[Route("api")]
public class PhotosController(EntryService entries, TagService tags, PhotoService photos, AuditService audit) : ApiControllerBase
{
    private async Task<EntryDto> DtoAsync(Models.JournalEntry e)
    {
        var key = await entries.KeyAsync(UserId);
        return entries.ToDto(key, e, e.Tags, await tags.NamesAsync(UserId, key), e.Ai);
    }

    private static async Task<byte[]?> ReadAsync(IFormFile? f, int max)
    {
        if (f is null || f.Length == 0 || f.Length > max) return null;
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// <summary>Adds a photo to the end of an entry's gallery (a day not written in yet is made). Returns the entry.</summary>
    [HttpPost("entries/{key}/photos")]
    [RequestSizeLimit(4_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 4_000_000)]
    public async Task<IActionResult> Add(string key, [FromForm] IFormFile? image, [FromForm] IFormFile? thumb, [FromForm] int width, [FromForm] int height)
    {
        if (!EntryRef.TryParse(key, out var r)) return Problem400("Name an entry by its date (like 2026-12-02) or its id.");
        if (image is not null && image.Length > PhotoService.MaxImageBytes) return Problem400("That photo is too large.");
        var img = await ReadAsync(image, PhotoService.MaxImageBytes);
        var th = await ReadAsync(thumb, PhotoService.MaxThumbBytes);
        if (img is null || th is null) return Problem400("Choose a photo.");
        Models.JournalEntry? e;
        try { e = await photos.AddAsync(UserId, r, [new PhotoUpload(img, th, width, height)]); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        if (e is null) return NotFound();
        await audit.LogAsync(UserId, "PHOTO_ADDED");
        return Ok(await DtoAsync(e));
    }

    /// <summary>A photo's picture, or its preview (<paramref name="thumb"/>).</summary>
    [HttpGet("photos/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, [FromQuery] bool thumb = false)
    {
        var p = await photos.GetAsync(UserId, id, thumb);
        if (p is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        return File(p.Value.Bytes, p.Value.ContentType);
    }

    [HttpDelete("photos/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var e = await photos.DeleteAsync(UserId, id);
        if (e is null) return NotFound();
        await audit.LogAsync(UserId, "PHOTO_DELETED");
        return Ok(await DtoAsync(e));
    }

    [HttpPut("entries/{id:guid}/photos/order")]
    public async Task<IActionResult> Order(Guid id, PhotoOrderRequest request)
    {
        Models.JournalEntry? e;
        try { e = await photos.ReorderAsync(UserId, id, request.Ids ?? []); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        if (e is null) return NotFound();
        return Ok(await DtoAsync(e));
    }
}
