using System.Text.RegularExpressions;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Tags: names are encrypted; uniqueness (case-insensitive, per user) is
/// enforced by the database on a keyed hash of the lower-cased name.
/// </summary>
public partial class TagService(AppDbContext db)
{
    public const int MaxLength = 40, MaxPerEntry = 25;

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    /// <summary>Tidies a tag name: no leading #, single spaces, at most 40 characters. Empty when nothing is left.</summary>
    public static string Normalize(string? name)
    {
        var s = Spaces().Replace((name ?? "").Trim().TrimStart('#').Trim(), " ");
        s = new string(s.Where(c => !char.IsControl(c)).ToArray());
        return s.Length > MaxLength ? s[..MaxLength].TrimEnd() : s;
    }

    public static string IndexOf(UserKey key, string name) => key.Hash("tag:" + name.ToLowerInvariant());

    /// <summary>The user's tags, decrypted, by id (with which are journals, and their colors).</summary>
    public async Task<TagNames> NamesAsync(string userId, UserKey key)
    {
        var tags = await db.Tags.AsNoTracking().Where(t => t.UserId == userId).ToListAsync();
        var names = new TagNames();
        foreach (var t in tags)
        {
            names[t.Id] = key.Decrypt(t.NameEncrypted, Purpose.TagName);
            if (t.Kind == TagKind.Journal) names.Journals[t.Id] = t.Color ?? Journals.DefaultColor;
            if (t.Kind != TagKind.Topic) names.Kinds[t.Id] = t.Kind;
            if (t.Private) names.Private.Add(t.Id);
        }
        return names;
    }

    /// <summary>The journals that can be hashtags in an entry (all but private ones), by lower-cased name.</summary>
    public async Task<Dictionary<string, int>> HashtagsAsync(string userId, UserKey key)
    {
        var list = await db.Tags.AsNoTracking().Where(t => t.UserId == userId && t.Kind == TagKind.Journal && !t.Private)
            .Select(t => new { t.Id, t.NameEncrypted }).ToListAsync();
        var byName = new Dictionary<string, int>();
        foreach (var t in list) byName[key.Decrypt(t.NameEncrypted, Purpose.TagName).ToLowerInvariant()] = t.Id;
        return byName;
    }

    /// <summary>Finds or creates tags with these names (saved immediately). Returns them in the order given, without duplicates.</summary>
    public async Task<List<Tag>> GetOrCreateAsync(string userId, UserKey key, IEnumerable<string> names)
    {
        var wanted = names.Select(Normalize).Where(n => n.Length > 0).DistinctBy(n => n.ToLowerInvariant()).ToList();
        if (wanted.Count == 0) return [];
        var indexes = wanted.ToDictionary(n => n, n => IndexOf(key, n));
        var idx = indexes.Values.ToList();
        var existing = await db.Tags.Where(t => t.UserId == userId && idx.Contains(t.NameIndex)).ToListAsync();
        var result = new List<Tag>();
        foreach (var name in wanted)
        {
            var tag = existing.FirstOrDefault(t => t.NameIndex == indexes[name]);
            if (tag is null)
            {
                tag = new Tag { UserId = userId, NameEncrypted = key.Encrypt(name, Purpose.TagName), NameIndex = indexes[name] };
                db.Tags.Add(tag);
                try { await db.SaveChangesAsync(); }
                catch (DbUpdateException)
                {
                    // Created at the same moment elsewhere: use that one.
                    db.Entry(tag).State = EntityState.Detached;
                    tag = await db.Tags.FirstAsync(t => t.UserId == userId && t.NameIndex == indexes[name]);
                }
                existing.Add(tag);
            }
            result.Add(tag);
        }
        return result;
    }

    /// <summary>Removes tags no entry uses any more.</summary>
    public async Task DeleteUnusedAsync(string userId) =>
        await db.Tags.Where(t => t.UserId == userId && t.Kind != TagKind.Journal && !t.Entries.Any()).ExecuteDeleteAsync();
}

/// <summary>Tag names by id; <see cref="Journals"/> holds the journals among them, with their colors.</summary>
public class TagNames : Dictionary<int, string>
{
    public Dictionary<int, string> Journals { get; } = [];
    /// <summary>The private journals among them.</summary>
    public HashSet<int> Private { get; } = [];
    /// <summary>What the tags that aren't ordinary topics are.</summary>
    public Dictionary<int, TagKind> Kinds { get; } = [];
}
