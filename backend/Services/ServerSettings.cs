using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>Server-wide settings: the admin page's choice if made, else configuration.</summary>
public class ServerSettings(AppDbContext db, IConfiguration config)
{
    public const string RegistrationKey = "registration-mode";
    public static readonly string[] RegistrationModes = ["first-only", "open", "closed"];

    /// <summary>first-only (only the first account, who becomes admin) | open | closed.</summary>
    public async Task<string> RegistrationModeAsync()
    {
        var saved = await db.ServerSettings.AsNoTracking().Where(s => s.Key == RegistrationKey).Select(s => s.Value).FirstOrDefaultAsync();
        var mode = (saved ?? config["Registration:Mode"] ?? "first-only").Trim().ToLowerInvariant();
        return RegistrationModes.Contains(mode) ? mode : "first-only";
    }

    public async Task SetAsync(string key, string value)
    {
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == key);
        if (row is null) db.ServerSettings.Add(new ServerSetting { Key = key, Value = value });
        else { row.Value = value; row.UpdatedAt = DateTime.UtcNow; }
        await db.SaveChangesAsync();
    }
}
