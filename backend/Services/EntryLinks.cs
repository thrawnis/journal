using System.Text.RegularExpressions;
using Journal.Models;
using Journal.Services.Formats;

namespace Journal.Services;

/// <summary>
/// Links between entries, written in the text as <c>[[2019-06-10]]</c> (a day),
/// <c>[[2019-06]]</c> / <c>[[2019]]</c> (that month's or year's entries) or
/// <c>[[Moving house]]</c> (a month or year entry by its title), each optionally
/// <c>[[target|shown text]]</c>. The frontend's components/wikiLink.ts reads the same syntax.
/// </summary>
public static partial class EntryLinks
{
    [GeneratedRegex(@"\[\[\s*([^\[\]\n|\s](?:[^\[\]\n|]{0,198}[^\[\]\n|\s])?)\s*(?:\|\s*([^\[\]\n]{1,200}?)\s*)?\]\]")]
    private static partial Regex Link();

    public record Found(string Target, int Index, int Length);

    /// <summary>The links in a text (their targets, as written).</summary>
    public static List<Found> In(string markdown) =>
        Link().Matches(markdown ?? "").Select(m => new Found(m.Groups[1].Value.Trim(), m.Index, m.Length)).ToList();

    /// <summary>A title as compared for links: spaces collapsed, case ignored.</summary>
    public static string TitleKey(string? title) => EntryService.NormalizeTitle(title).ToLowerInvariant();

    /// <summary>Whether a link target names this entry.</summary>
    public static bool Names(string target, JournalEntry e, string? title)
    {
        var period = Period.Of(e);
        if (string.Equals(target, period.Key, StringComparison.Ordinal)) return true;
        return !period.IsDay && !string.IsNullOrWhiteSpace(title) && TitleKey(target) == TitleKey(title);
    }

    /// <summary>About 200 characters of plain text around a link.</summary>
    public static string Snippet(string markdown, Found link)
    {
        var lineStart = markdown.LastIndexOf('\n', Math.Max(0, link.Index - 1)) + 1;
        var lineEnd = markdown.IndexOf('\n', link.Index + link.Length);
        var line = markdown[lineStart..(lineEnd < 0 ? markdown.Length : lineEnd)];
        var plain = Blur.StripMarks(MarkdownText.ToPlainText(line)).Replace('\n', ' ').Trim();
        return plain.Length > 200 ? plain[..199] + "…" : plain;
    }
}
