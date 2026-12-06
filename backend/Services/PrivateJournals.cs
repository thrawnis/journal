using System.Security.Claims;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Private journals: their entries are left out of the feed, days, search, On this day, Ask, links and the Trash
/// until the person confirms it's them, and then shown on that sign-in only, for as long as they keep using the
/// app (<see cref="Idle"/>), until they hide them again or sign out.
/// </summary>
public class PrivateJournals(AppDbContext db)
{
    /// <summary>Private journals hide themselves again after this long without a request.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);

    public static string? FamilyOf(ClaimsPrincipal user) => user.FindFirstValue(JwtService.FamilyClaim);

    public Task<int[]> PrivateIdsAsync(string userId) =>
        db.Tags.AsNoTracking().Where(t => t.UserId == userId && t.Kind == TagKind.Journal && t.Private).Select(t => t.Id).ToArrayAsync();

    /// <summary>When the private journals shown on this sign-in hide again, or null when they're hidden. <paramref name="touch"/> keeps them shown a while longer.</summary>
    public async Task<DateTime?> ShownUntilAsync(string userId, string? family, bool touch = false)
    {
        if (string.IsNullOrEmpty(family)) return null;
        var now = DateTime.UtcNow;
        var row = await db.PrivateUnlocks.FirstOrDefaultAsync(u => u.UserId == userId && u.FamilyId == family && u.ExpiresAt > now);
        if (row is null) return null;
        // At most one write a minute.
        if (touch && row.ExpiresAt < now + Idle - TimeSpan.FromMinutes(1))
        {
            row.ExpiresAt = now + Idle;
            await db.SaveChangesAsync();
        }
        return row.ExpiresAt;
    }

    public async Task<DateTime> ShowAsync(string userId, string family)
    {
        var now = DateTime.UtcNow;
        await db.PrivateUnlocks.Where(u => u.UserId == userId && (u.FamilyId == family || u.ExpiresAt <= now)).ExecuteDeleteAsync();
        var row = new PrivateUnlock { UserId = userId, FamilyId = family, ExpiresAt = now + Idle };
        db.PrivateUnlocks.Add(row);
        await db.SaveChangesAsync();
        return row.ExpiresAt;
    }

    /// <summary>Hides them again on this sign-in (or on every one, when <paramref name="family"/> is null).</summary>
    public Task HideAsync(string userId, string? family) =>
        db.PrivateUnlocks.Where(u => u.UserId == userId && (family == null || u.FamilyId == family)).ExecuteDeleteAsync();
}

/// <summary>Controllers (or actions) that need every entry, private ones included, whether or not they're shown: export and import.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class SeesPrivateJournalsAttribute : Attribute;

/// <summary>Before each request of someone with private journals not shown on this sign-in, hides their entries (<see cref="AppDbContext.HiddenJournalIds"/>).</summary>
public class PrivateJournalsFilter(AppDbContext db, PrivateJournals journals) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = context.HttpContext.User;
        var userId = user.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") : null;
        if (userId is not null && !context.ActionDescriptor.EndpointMetadata.OfType<SeesPrivateJournalsAttribute>().Any())
        {
            var ids = await journals.PrivateIdsAsync(userId);
            if (ids.Length > 0 && await journals.ShownUntilAsync(userId, PrivateJournals.FamilyOf(user), touch: true) is null)
                db.HiddenJournalIds = ids;
        }
        await next();
    }
}
