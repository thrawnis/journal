using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Ai;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

/// <summary>
/// AI features. Every endpoint refuses unless the server has an AI server set
/// up AND this user has turned AI on — users can turn it off at any time, and
/// nothing of theirs is sent to the AI while it's off.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai")]
public class AiController(AppDbContext db, IAiClient ai, AiEntryProcessor processor, AiTagClassifier classifier, AiAskJobs asks, BusyTracker busy, AuditService audit, AiPrompts prompts, AiTagTidier tidier) : ApiControllerBase
{
    private async Task<(ApplicationUser? user, IActionResult? refusal)> AllowedAsync()
    {
        if (!ai.IsConfigured) return (null, StatusCode(503, new { message = "AI isn't set up on this server." }));
        var user = await db.Users.FirstAsync(u => u.Id == UserId);
        if (!user.AiEnabled) return (null, StatusCode(403, new { message = "AI is turned off for your account. Turn it on in Settings → AI." }));
        return (user, null);
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status()
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == UserId);
        var q = db.Entries.AsNoTracking().Where(e => e.UserId == UserId && e.ContentEncrypted != "");
        var total = await q.CountAsync();
        var done = await q.CountAsync(e => e.Ai != null && e.Ai.ProcessedHash == e.ContentHash);
        var failed = await q.CountAsync(e => e.Ai != null && e.Ai.Error != null);
        // Why, in a sentence (no journal text: errors are about the AI server).
        var lastError = failed == 0 ? null : await q.Where(e => e.Ai != null && e.Ai.Error != null)
            .OrderByDescending(e => e.Ai!.AttemptAt).Select(e => e.Ai!.Error).FirstOrDefaultAsync();
        return Ok(new
        {
            serverConfigured = ai.IsConfigured,
            semanticSearch = ai.EmbeddingsConfigured,
            enabled = user.AiEnabled,
            entries = total, processed = done, failed, lastError,
        });
    }

    /// <summary>Summarize and tag one day now, instead of waiting for the background pass.</summary>
    [HttpPost("entries/{key}/process")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> Process(string key, CancellationToken ct)
    {
        var (user, refusal) = await AllowedAsync();
        if (refusal is not null) return refusal;
        if (!EntryRef.TryParse(key, out var r)) return Problem400("Name an entry by its date (like 2026-12-02) or its id.");
        var id = await r.In(db.Entries, UserId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (id is null) return NotFound();
        using var _ = busy.Ai();
        var ok = await processor.ProcessAsync(user!, id.Value, ct);
        var error = await db.EntryAiData.Where(a => a.EntryId == id && a.UserId == UserId).Select(a => a.Error).FirstOrDefaultAsync(ct);
        return ok ? Ok(new { ok }) : StatusCode(502, new { message = error ?? "The AI couldn't process this entry." });
    }

    /// <summary>
    /// After an outage: queues every entry whose AI processing failed for the next background pass
    /// (within a minute) instead of waiting out the 30-minute retry.
    /// </summary>
    [HttpPost("retry")]
    public async Task<IActionResult> Retry()
    {
        var (_, refusal) = await AllowedAsync();
        if (refusal is not null) return refusal;
        var n = await db.EntryAiData.Where(a => a.UserId == UserId && a.Error != null && a.Entry.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AttemptAt, (DateTime?)null));
        return Ok(new { queued = n });
    }

    /// <summary>People &amp; places: asks the AI which of the person's tags are people or places (sends tag names only).</summary>
    [HttpPost("people-places")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> PeoplePlaces(CancellationToken ct)
    {
        var (user, refusal) = await AllowedAsync();
        if (refusal is not null) return refusal;
        try
        {
            using var _ = busy.Ai();
            var (people, places) = await classifier.ClassifyAsync(user!, ct);
            return Ok(new { people, places });
        }
        catch (AiUnavailableException ex) { return StatusCode(502, new { message = ex.Message }); }
    }

    /// <summary>
    /// Sorts older, narrower AI tags into broad themes, a step at a time: call it again with <c>after</c> = the answer's
    /// <c>next</c> until that's null. Sends only tag names.
    /// </summary>
    [HttpPost("tags/tidy")]
    public async Task<IActionResult> TidyTags(CancellationToken ct, [FromQuery] int after = 0)
    {
        var (user, refusal) = await AllowedAsync();
        if (refusal is not null) return refusal;
        try
        {
            using var _ = busy.Ai();
            return Ok(await tidier.StepAsync(user!.Id, after, ct));
        }
        catch (AiUnavailableException ex) { return StatusCode(502, new { message = ex.Message }); }
    }

    /// <summary>Removes the tags the AI added, everywhere. The person's own tags stay. Works even when AI is off.</summary>
    [HttpDelete("tags")]
    public async Task<IActionResult> DeleteTags()
    {
        await AiEntryProcessor.DeleteAiTagsAsync(db, UserId);
        return NoContent();
    }

    /// <summary>Writing prompts for today, following up on the last couple of weeks' summaries.</summary>
    [HttpPost("prompts")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> Prompts([FromQuery] string? today, CancellationToken ct)
    {
        var (user, refusal) = await AllowedAsync();
        if (refusal is not null) return refusal;
        var day = EntriesController.TryDate(today, out var d) ? d : DateOnly.FromDateTime(DateTime.UtcNow);
        try
        {
            using var _ = busy.Ai();
            return Ok(new { prompts = await prompts.SuggestAsync(user!, day, ct) });
        }
        catch (AiUnavailableException ex) { return StatusCode(502, new { message = ex.Message }); }
    }

    /// <summary>
    /// Starts answering a question in the background (it can take minutes when the AI reads a lot); the page polls
    /// <c>GET ask/{id}</c> for progress and the answer.
    /// </summary>
    [HttpPost("ask")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> Ask(AskRequest request)
    {
        var (user, refusal) = await AllowedAsync();
        if (refusal is not null) return refusal;
        if (!user!.AiSearch) return StatusCode(403, new { message = "Turn on \"Let AI read my journal to answer questions\" in Settings → AI to use Ask." });
        try { AiAskService.Validate(request.Question); }
        catch (ArgumentException ex) { return Problem400(ex.Message); }
        var job = asks.Start(user.Id, request, db.HiddenJournalIds);
        return Accepted(new { id = job.Id });
    }

    /// <summary>Where the question has got to; the answer is handed over once.</summary>
    [HttpGet("ask/{id:guid}")]
    public IActionResult AskStatus(Guid id)
    {
        var job = asks.Get(UserId, id);
        if (job is null) return NotFound(new { message = "That question is no longer being answered. Ask it again." });
        if (!job.Finished)
        {
            var p = job.Progress;
            return Ok(new { state = "working", stage = p.Stage, done = p.Done, total = p.Total });
        }
        asks.Remove(job);
        return job.Result is not null ? Ok(new { state = "done", result = job.Result }) : Ok(new { state = "error", message = job.Error });
    }

    [HttpDelete("ask/{id:guid}")]
    public IActionResult StopAsk(Guid id)
    {
        if (asks.Get(UserId, id) is { } job) asks.Remove(job);
        return NoContent();
    }

    /// <summary>Deletes all AI-made data for this user (summaries, AI tags, embeddings). Works even when AI is off.</summary>
    [HttpDelete("data")]
    public async Task<IActionResult> DeleteData()
    {
        var n = await AiEntryProcessor.DeleteAiDataAsync(db, UserId);
        await audit.LogAsync(UserId, "AI_DATA_DELETED");
        return Ok(new { entries = n });
    }
}
