using System.Net;
using Journal.Data;
using Journal.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Journal.Controllers;

[ApiController]
[Route("api/system")]
public class SystemController(AppDbContext db, BusyTracker busy) : ControllerBase
{
    /// <summary>Health check for Docker: the API is up and the database answers.</summary>
    [HttpGet("health")]
    public async Task<IActionResult> Health()
    {
        try { return await db.Database.CanConnectAsync() ? Ok(new { ok = true }) : StatusCode(503, new { ok = false }); }
        catch { return StatusCode(503, new { ok = false }); }
    }

    /// <summary>
    /// For rebuild.sh: is work running that a restart would cut off? Answers
    /// only requests made directly on this machine (not through the web proxy).
    /// </summary>
    [HttpGet("busy")]
    public IActionResult Busy()
    {
        var remote = HttpContext.Connection.RemoteIpAddress;
        var forwarded = Request.Headers.ContainsKey("X-Forwarded-For") || Request.Headers.ContainsKey("X-Original-For") || Request.Headers.ContainsKey("X-Real-IP");
        var local = remote is not null && (IPAddress.IsLoopback(remote) || remote.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(remote.MapToIPv4())
            || IsDockerHostGateway(remote));
        if (forwarded || !local) return NotFound();
        return Ok(new { busy = busy.ImportRunning || busy.AiRunning, import = busy.ImportRunning, ai = busy.AiRunning });
    }

    // Requests from the host to a published port arrive from the bridge gateway (172.x.0.1).
    private static bool IsDockerHostGateway(IPAddress ip)
    {
        var v4 = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        var b = v4.GetAddressBytes();
        return b.Length == 4 && b[0] == 172 && b[1] >= 16 && b[1] <= 31 && b[3] == 1;
    }
}
