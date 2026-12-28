using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// The topics the AI may tag an entry with: a short list of broad themes, plus the tags the person uses
/// themselves. Anything else it comes up with is dropped, so its tags stay few enough to browse by.
/// </summary>
public static class Themes
{
    public static readonly string[] All =
    [
        "family", "friends", "relationships", "pets", "work", "learning", "money", "home", "food", "health", "mental health",
        "exercise", "outdoors", "travel", "hobbies", "culture", "celebrations", "faith", "loss", "goals",
    ];

    /// <summary>
    /// The topics open to the AI for this person, by lower-cased name: the themes (but not one that's the name of a journal
    /// of theirs, or that they've marked as a person or place) and the topic tags they've put on entries themselves.
    /// </summary>
    public static async Task<Dictionary<string, string>> AllowedAsync(AppDbContext db, string userId, UserKey key, CancellationToken ct = default)
    {
        var tags = await db.Tags.AsNoTracking().Where(t => t.UserId == userId)
            .Select(t => new { t.NameEncrypted, t.Kind, Own = t.KindByUser || t.Entries.Any(e => e.Source == TagSource.User || e.Source == TagSource.Import) })
            .ToListAsync(ct);
        var allowed = All.ToDictionary(t => t, t => t);
        foreach (var t in tags)
        {
            var name = key.Decrypt(t.NameEncrypted, Purpose.TagName);
            if (t.Kind != TagKind.Topic) allowed.Remove(name.ToLowerInvariant());
            else if (t.Own) allowed[name.ToLowerInvariant()] = name;
        }
        return allowed;
    }
}
