using Journal.Data;
using Journal.Models;

namespace Journal.Services;

/// <summary>Records security events (never journal content).</summary>
public class AuditService(AppDbContext db, IHttpContextAccessor http)
{
    public async Task LogAsync(string userId, string evt, string? detail = null)
    {
        var ctx = http.HttpContext;
        db.AuditEvents.Add(new AuditEvent
        {
            UserId = userId,
            Event = evt,
            Detail = detail?[..Math.Min(detail.Length, 300)],
            Ip = ctx?.Connection.RemoteIpAddress?.ToString(),
            Device = DeviceName.From(ctx?.Request.Headers.UserAgent.ToString()),
        });
        await db.SaveChangesAsync();
    }
}

public static class DeviceName
{
    /// <summary>"iPhone · Safari" style description from a User-Agent.</summary>
    public static string? From(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return null;
        var os = ua.Contains("iPhone") ? "iPhone" : ua.Contains("iPad") ? "iPad" : ua.Contains("Android") ? "Android"
            : ua.Contains("Mac OS X") ? "Mac" : ua.Contains("Windows") ? "Windows" : ua.Contains("CrOS") ? "Chromebook"
            : ua.Contains("Linux") ? "Linux" : "Unknown device";
        var browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("Firefox/") ? "Firefox" : ua.Contains("Chrome/") ? "Chrome"
            : ua.Contains("Safari/") ? "Safari" : "";
        return browser.Length > 0 ? $"{os} · {browser}" : os;
    }
}
