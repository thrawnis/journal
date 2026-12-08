using System.Text.Json;
using System.Text.RegularExpressions;
using Journal.Auth;
using Journal.Models;

namespace Journal.Services;

/// <summary>The topics the AI may suggest blurring (flags; the person chooses them in Settings → AI).</summary>
[Flags]
public enum BlurTopics
{
    None = 0,
    Health = 1,
    Sexual = 2,
    Mental = 4,
    Other = 8,
    All = Health | Sexual | Mental | Other,
}

/// <summary>A passage the AI thinks may be sensitive, quoted from the entry, and its topic.</summary>
public record BlurPart(string Quote, string Topic);
/// <summary>What the AI suggests blurring in one entry: some passages, or (Whole) all of it.</summary>
public record BlurSuggestion(bool Whole, List<BlurPart> Parts)
{
    public bool Any => Whole || Parts.Count > 0;
}

/// <summary>
/// Blurring. A passage written as <c>||like this||</c> (inside one paragraph) is shown blurred, and so is a whole
/// entry with <see cref="JournalEntry.Blurred"/>, until the person confirms it's them. The marks are part of the
/// Markdown, so they're encrypted with it and go through every export and import as they are. The same rule is in
/// the frontend (<c>utils/blur.ts</c>).
/// </summary>
public static partial class Blur
{
    /// <summary>How long blurred text stays shown after the person confirms it's them (the app counts it down while they're idle).</summary>
    public const int ShowMinutes = 30;
    public const int MaxParts = 8, MaxQuoteChars = 600, MinQuoteChars = 3;
    /// <summary>Stands for "the whole entry" in the list of rejected suggestions.</summary>
    public const string WholeKey = "\u0000whole";

    public static readonly IReadOnlyDictionary<string, BlurTopics> TopicNames = new Dictionary<string, BlurTopics>
    {
        ["health"] = BlurTopics.Health, ["sexual"] = BlurTopics.Sexual, ["mental"] = BlurTopics.Mental, ["other"] = BlurTopics.Other,
    };

    /// <summary>Opening <c>||</c> before a non-space, closing <c>||</c> after one; never across a blank line.</summary>
    [GeneratedRegex(@"\|\|(?=[^\s|])((?:(?!\n\s*\n)[\s\S])*?[^\s|\\])\|\|(?!\|)")]
    public static partial Regex Mark();

    public static bool HasMarks(string? markdown) => !string.IsNullOrEmpty(markdown) && Mark().IsMatch(markdown);

    /// <summary>Text without the <c>||</c> marks (for snippets and previews).</summary>
    public static string StripMarks(string text) => string.IsNullOrEmpty(text) ? text : Mark().Replace(text, m => m.Groups[1].Value);

    /// <summary>Whether lists should show this entry's summary, snippet or preview blurred.</summary>
    public static bool Shows(JournalEntry e, string markdown) => e.Blurred || HasMarks(markdown);

    /// <summary>
    /// Keeps the passages that can be blurred as they are: quoted exactly from the text, not already blurred,
    /// on a topic the person chose, not turned down before; at most <see cref="MaxParts"/>, no repeats.
    /// </summary>
    public static BlurSuggestion Clean(string markdown, BlurSuggestion s, BlurTopics topics, ISet<string> rejected)
    {
        var marked = Mark().Matches(markdown).Select(m => (m.Index, End: m.Index + m.Length)).ToList();
        var parts = new List<BlurPart>();
        foreach (var p in s.Parts)
        {
            var quote = p.Quote.Trim();
            if (quote.Length < MinQuoteChars || quote.Length > MaxQuoteChars || quote.Contains('\n') || quote.Contains("||")) continue;
            if (!TopicNames.TryGetValue(p.Topic.Trim().ToLowerInvariant(), out var topic) || !topics.HasFlag(topic)) continue;
            if (rejected.Contains(quote) || parts.Any(x => x.Quote == quote)) continue;
            // Somewhere in the text that isn't blurred yet.
            var found = false;
            for (var i = markdown.IndexOf(quote, StringComparison.Ordinal); i >= 0; i = markdown.IndexOf(quote, i + 1, StringComparison.Ordinal))
                if (!marked.Any(m => i < m.End && i + quote.Length > m.Index)) { found = true; break; }
            if (!found) continue;
            parts.Add(new BlurPart(quote, topic.ToString().ToLowerInvariant()));
            if (parts.Count == MaxParts) break;
        }
        return new BlurSuggestion(s.Whole && topics != BlurTopics.None && !rejected.Contains(WholeKey), parts);
    }

    /// <summary>The current suggestion for an entry: only while it was made from the entry's text as it is now, and the entry isn't blurred as a whole.</summary>
    public static BlurSuggestion? Current(UserKey key, JournalEntry e, EntryAiData? ai) => e.Blurred ? null : Stored(key, e, ai);

    /// <summary>The suggestion made from the entry's current text, if any.</summary>
    public static BlurSuggestion? Stored(UserKey key, JournalEntry e, EntryAiData? ai)
    {
        if (ai is null || ai.ProcessedHash != e.ContentHash) return null;
        var json = key.DecryptOrNull(ai.BlurSuggestionEncrypted, Purpose.BlurSuggestion);
        if (json is null) return null;
        try
        {
            var s = JsonSerializer.Deserialize<BlurSuggestion>(json, Json);
            return s is { Any: true } ? s with { Parts = s.Parts ?? [] } : null;
        }
        catch (JsonException) { return null; }
    }

    public static HashSet<string> Rejected(UserKey key, EntryAiData? ai)
    {
        var json = key.DecryptOrNull(ai?.BlurRejectedEncrypted, Purpose.BlurRejected);
        if (json is null) return new(StringComparer.Ordinal);
        try { return new(JsonSerializer.Deserialize<List<string>>(json) ?? [], StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    public static string? Seal(UserKey key, BlurSuggestion? s) =>
        s is { Any: true } ? key.Encrypt(JsonSerializer.Serialize(s, Json), Purpose.BlurSuggestion) : null;

    public static string SealRejected(UserKey key, IEnumerable<string> rejected) =>
        key.Encrypt(JsonSerializer.Serialize(rejected.TakeLast(300).ToList()), Purpose.BlurRejected);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
