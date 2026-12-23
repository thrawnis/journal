using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Journal.Controllers;

public record DraftSyncRequest(List<SealedDraft>? Drafts);

/// <summary>Offline writing (<see cref="OfflineDrafts"/>): the key devices seal drafts with, and sending them in.</summary>
[ApiController]
[Authorize]
[Route("api/drafts")]
public class DraftsController(OfflineDrafts drafts, AuditService audit) : ApiControllerBase
{
    [HttpGet("key")]
    public async Task<IActionResult> Key()
    {
        var (publicKey, keyId) = await drafts.KeyAsync(UserId);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { publicKey, keyId });
    }

    [HttpPost("sync")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> Sync(DraftSyncRequest r)
    {
        var list = r.Drafts ?? [];
        if (list.Count > OfflineDrafts.MaxPerSync) return Problem400($"Send at most {OfflineDrafts.MaxPerSync} drafts at a time.");
        var results = await drafts.SyncAsync(UserId, list);
        if (results.Count > 0) await audit.LogAsync(UserId, "OFFLINE_DRAFTS", $"{results.Count(x => x.Status is "saved" or "new" or "history")} saved");
        return Ok(new { results });
    }
}
