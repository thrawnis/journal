using Journal.Data;
using Journal.Services;
using Journal.Services.Ai;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>
/// Voice notes kept with entries (recorded in the browser, kept encrypted with the user's key, only ever sent back to
/// their owner, never cached), and speech to text through the server's transcription model, for people who turned AI on.
/// </summary>
[ApiController]
[Authorize]
[Route("api")]
public class VoiceNotesController(AppDbContext db, EntryService entries, TagService tags, VoiceNoteService voices, ITranscriber transcriber,
    AuditService audit, ILogger<VoiceNotesController> log) : ApiControllerBase
{
    private const long MaxRequest = VoiceNoteService.MaxBytes + 100_000;

    private async Task<EntryDto> DtoAsync(Models.JournalEntry e)
    {
        var key = await entries.KeyAsync(UserId);
        return entries.ToDto(key, e, e.Tags, await tags.NamesAsync(UserId, key), e.Ai);
    }

    private static async Task<byte[]?> ReadAsync(IFormFile? f)
    {
        if (f is null || f.Length == 0 || f.Length > VoiceNoteService.MaxBytes) return null;
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// <summary>Keeps a recording with an entry (a day not written in yet is made). Returns the entry.</summary>
    [HttpPost("entries/{key}/voice")]
    [RequestSizeLimit(MaxRequest)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequest)]
    public async Task<IActionResult> Add(string key, [FromForm] IFormFile? audio, [FromForm] int seconds)
    {
        if (!EntryRef.TryParse(key, out var r)) return Problem400("Name an entry by its date (like 2026-12-02) or its id.");
        if (audio is not null && audio.Length > VoiceNoteService.MaxBytes) return Problem400("That recording is too large.");
        var bytes = await ReadAsync(audio);
        if (bytes is null) return Problem400("Record something first.");
        Models.JournalEntry? e;
        try { e = await voices.AddAsync(UserId, r, new VoiceUpload(bytes, seconds)); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        if (e is null) return NotFound();
        await audit.LogAsync(UserId, "VOICE_NOTE_ADDED");
        return Ok(await DtoAsync(e));
    }

    [HttpGet("voice/{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var v = await voices.GetAsync(UserId, id);
        if (v is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        return File(v.Value.Bytes, v.Value.ContentType, enableRangeProcessing: true);
    }

    [HttpDelete("voice/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var e = await voices.DeleteAsync(UserId, id);
        if (e is null) return NotFound();
        await audit.LogAsync(UserId, "VOICE_NOTE_DELETED");
        return Ok(await DtoAsync(e));
    }

    /// <summary>The words of a kept voice note (not stored: the person chooses whether to add them to the entry).</summary>
    [HttpPost("voice/{id:guid}/transcribe")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> Transcribe(Guid id, CancellationToken ct)
    {
        if (await RefusalAsync() is { } no) return no;
        var v = await voices.GetAsync(UserId, id);
        if (v is null) return NotFound();
        return await TextAsync(v.Value.Bytes, v.Value.ContentType, ct);
    }

    /// <summary>Dictation: the words of a recording that isn't kept.</summary>
    [HttpPost("ai/transcribe")]
    [EnableRateLimiting("ai")]
    [RequestSizeLimit(MaxRequest)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequest)]
    public async Task<IActionResult> Dictate([FromForm] IFormFile? audio, CancellationToken ct)
    {
        if (await RefusalAsync() is { } no) return no;
        if (audio is not null && audio.Length > VoiceNoteService.MaxBytes) return Problem400("That recording is too long.");
        var bytes = await ReadAsync(audio);
        if (bytes is null) return Problem400("Record something first.");
        if (VoiceNoteService.Sniff(bytes) is not { } type) return Problem400("That isn't a recording this app can read.");
        return await TextAsync(bytes, type, ct);
    }

    /// <summary>Nothing goes to the transcription server for someone who hasn't turned AI on.</summary>
    private async Task<IActionResult?> RefusalAsync()
    {
        if (!transcriber.IsConfigured) return Problem400("Speech to text isn't set up on this server.");
        var on = await db.Users.AsNoTracking().Where(u => u.Id == UserId).Select(u => u.AiEnabled).FirstOrDefaultAsync();
        return on ? null : Problem400("Turn on AI features in Settings → AI to turn speech into text.");
    }

    private async Task<IActionResult> TextAsync(byte[] audio, string type, CancellationToken ct)
    {
        try { return Ok(new { text = await transcriber.TranscribeAsync(audio, type, ct) }); }
        catch (AiUnavailableException ex)
        {
            log.LogWarning("Transcription failed: {Message}", ex.Message);
            return StatusCode(503, new { message = ex.Message });
        }
    }
}
