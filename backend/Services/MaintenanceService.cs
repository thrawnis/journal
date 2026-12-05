using Journal.Data;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>Daily housekeeping: drops expired sessions, used identity checks, activity older than a year, and entries in the Trash for over 30 days.</summary>
public class MaintenanceService(IServiceScopeFactory scopes, ILogger<MaintenanceService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTime.UtcNow;
                await db.RefreshTokens.Where(r => r.ExpiresAt < now.AddDays(-7)).ExecuteDeleteAsync(ct);
                await db.ReauthTokens.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(ct);
                await db.AuditEvents.Where(a => a.At < now.AddDays(-365)).ExecuteDeleteAsync(ct);
                await Trash.PurgeAsync(db, now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Maintenance pass failed"); }
            await Task.Delay(TimeSpan.FromHours(24), ct);
        }
    }
}
