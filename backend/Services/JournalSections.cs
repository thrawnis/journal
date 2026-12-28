using System.Text;
using System.Text.RegularExpressions;
using Journal.Services.Formats;

namespace Journal.Services;

/// <summary>A stretch of an entry: the journals its hashtag line names (none for the text above the first one), and its Markdown.</summary>
public record JournalSection(IReadOnlyList<int> Journals, string Text);

/// <summary>
/// Journal hashtags. A line of its own holding only a journal's hashtag (<c>#Work</c>, or several: <c>#Work #Family</c>)
/// starts a section that runs to the next such line. The line must follow a blank line (or another hashtag line, or start
/// the text), and name only journals the person has, whatever the case; private journals don't count (they hide whole entries).
/// Anything else is ordinary text, and text above the first hashtag is in no journal. Hashtags are the only way an entry gets into
/// a journal, except a private one, which hides whole entries and so is ticked (<see cref="File"/> turns ticks into hashtags).
/// The same rules are in the frontend (<c>utils/sections.ts</c>).
/// </summary>
public static partial class JournalSections
{
    [GeneratedRegex(@"\s+(?=#)")] private static partial Regex BetweenTags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\\([!-/:-@\[-`{-~])")] private static partial Regex Escaped();
    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})(.*)$")] private static partial Regex Fence();

    /// <summary>A journal whose name has " #" in it can't be written as a hashtag.</summary>
    public static bool CanMark(string name) => name.Length > 0 && !BetweenTags().IsMatch(name);

    /// <summary>The hashtag line for these journals.</summary>
    public static string Line(IEnumerable<string> names) => string.Join(" ", names.Select(n => "#" + MarkdownText.EscapeInline(n)));

    /// <summary>The journals a hashtag line names, or null when it isn't one. <paramref name="journals"/>: ids by lower-cased name.</summary>
    private static List<int>? Parse(string line, IReadOnlyDictionary<string, int> journals)
    {
        if (!(line.StartsWith('#') || line.StartsWith("\\#", StringComparison.Ordinal)) || line.Length > 2000) return null;
        var plain = Escaped().Replace(line, "$1").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&").TrimEnd();
        var ids = new List<int>();
        foreach (var part in BetweenTags().Split(plain))
        {
            if (part.Length < 2 || part[0] != '#' || char.IsWhiteSpace(part[1])) return null;
            if (!journals.TryGetValue(Spaces().Replace(part[1..], " ").ToLowerInvariant(), out var id)) return null;
            if (!ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    /// <summary>Each line of the text, with the journals it names when it's a hashtag line. Lines in code blocks never are.</summary>
    private static IEnumerable<(string line, List<int>? marker)> Lines(string text, IReadOnlyDictionary<string, int> journals)
    {
        string? fence = null;
        var free = true;   // at the start, after a blank line, or after another hashtag line
        foreach (var line in text.Split('\n'))
        {
            var f = Fence().Match(line);
            if (fence is not null)
            {
                if (f.Success && f.Groups[1].Value[0] == fence[0] && f.Groups[1].Length >= fence.Length && f.Groups[2].Value.Trim().Length == 0) fence = null;
                free = false;
                yield return (line, null);
                continue;
            }
            if (f.Success && !(f.Groups[1].Value[0] == '`' && f.Groups[2].Value.Contains('`'))) { fence = f.Groups[1].Value; free = false; yield return (line, null); continue; }
            var marker = free ? Parse(line, journals) : null;
            free = marker is not null || line.Trim().Length == 0;
            yield return (line, marker);
        }
    }

    /// <summary>The entry in sections, in order. The first is the text above any hashtag (left out when there's none).</summary>
    public static List<JournalSection> Split(string text, IReadOnlyDictionary<string, int> journals)
    {
        var result = new List<JournalSection>();
        var current = new List<int>();
        var lines = new List<string>();
        void Close()
        {
            var body = string.Join("\n", lines).Trim('\n');
            if (current.Count > 0 || body.Trim().Length > 0) result.Add(new JournalSection(current, body));
            lines.Clear();
        }
        foreach (var (line, marker) in Lines(text, journals))
        {
            if (marker is null) { lines.Add(line); continue; }
            Close();
            current = marker;
        }
        Close();
        return result;
    }

    /// <summary>The journals the entry has sections for.</summary>
    public static HashSet<int> Named(string text, IReadOnlyDictionary<string, int> journals) =>
        journals.Count == 0 || !text.Contains('#') ? [] : Split(text, journals).SelectMany(s => s.Journals).ToHashSet();

    /// <summary>Rewrites the hashtag lines naming a journal (renamed, or merged into another); all other text stays exactly as it is.</summary>
    public static string Rewrite(string text, IReadOnlyDictionary<string, int> journals, int id, Func<int, string> newName)
    {
        var sb = new StringBuilder(text.Length);
        var first = true;
        foreach (var (line, marker) in Lines(text, journals))
        {
            if (!first) sb.Append('\n');
            first = false;
            sb.Append(marker?.Contains(id) == true ? Line(marker.Select(newName).Distinct(StringComparer.OrdinalIgnoreCase)) : line);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Files an entry in these journals by hashtag: a line at the top, over the text no hashtag covers yet. When there's no such
    /// text, the journals it isn't in yet get a line at the end. No other text changes. Journals that can't be written as hashtags are left out.
    /// </summary>
    public static string File(string text, IReadOnlyDictionary<string, int> journals, IEnumerable<int> ids, Func<int, string> name)
    {
        var can = journals.Values.ToHashSet();
        var add = ids.Distinct().Where(id => can.Contains(id) && CanMark(name(id))).ToList();
        if (add.Count == 0) return text;
        var parts = Split(text, journals);
        if (parts.Count > 0 && parts[0].Journals.Count == 0) return Line(add.Select(name)) + "\n\n" + text.TrimStart('\n');
        var there = parts.SelectMany(p => p.Journals).ToHashSet();
        add.RemoveAll(there.Contains);
        if (add.Count == 0) return text;
        var line = Line(add.Select(name)) + "\n";
        return parts.Count == 0 ? line : Closed(text).TrimEnd('\n') + "\n\n" + line;
    }

    /// <summary>
    /// The text without a journal's hashtags, when the whole entry is in that journal (every part with writing in it), or null when
    /// only some of it is.
    /// </summary>
    public static string? Unfile(string text, IReadOnlyDictionary<string, int> journals, int id, Func<int, string> name)
    {
        var parts = Split(text, journals);
        if (parts.Any(p => p.Text.Trim().Length > 0 && !p.Journals.Contains(id))) return null;
        // Without its line, a part would run on from the one before: fine from no journal to no journal only.
        for (var n = 1; n < parts.Count; n++)
            if (parts[n].Journals.All(j => j == id) && parts[n].Text.Trim().Length > 0 && parts[..n].Any(p => p.Journals.Any(j => j != id))) return null;
        var sb = new StringBuilder(text.Length);
        foreach (var (line, marker) in Lines(text, journals))
        {
            if (marker?.Contains(id) != true) { sb.Append(line).Append('\n'); continue; }
            var rest = marker.Where(j => j != id).ToList();
            if (rest.Count > 0) sb.Append(Line(rest.Select(name))).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>The writing alone, without its hashtag lines: for the AI (journal names are never sent to it), search snippets and previews.</summary>
    public static string WithoutHashtags(string text, IReadOnlyDictionary<string, int> journals) =>
        journals.Count == 0 || !text.Contains('#') ? text : string.Join("\n", Lines(text, journals).Where(l => l.marker is null).Select(l => l.line)).TrimStart('\n');

    /// <summary>Text that can be followed by more: a code block left open is closed, so it doesn't take in what comes next.</summary>
    public static string Closed(string text)
    {
        string? fence = null;
        foreach (var line in text.Split('\n'))
        {
            var f = Fence().Match(line);
            if (!f.Success) continue;
            if (fence is null) { if (!(f.Groups[1].Value[0] == '`' && f.Groups[2].Value.Contains('`'))) fence = f.Groups[1].Value; }
            else if (f.Groups[1].Value[0] == fence[0] && f.Groups[1].Length >= fence.Length && f.Groups[2].Value.Trim().Length == 0) fence = null;
        }
        return fence is null ? text : text.TrimEnd('\n') + "\n" + fence;
    }
}
