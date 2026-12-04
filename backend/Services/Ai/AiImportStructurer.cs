using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Journal.Models;
using Journal.Services.Formats;

namespace Journal.Services.Ai;

/// <summary>What the AI found in a loosely structured document: the days, any text before the first day, and notes for the person.</summary>
public record AiStructureResult(List<ImportedEntry> Entries, string? Undated, List<string> Warnings);

/// <summary>
/// Turns a loosely structured document (a Word file someone kept as a diary,
/// say) into days the app can import.
///
/// The AI is asked only WHERE each day begins and WHAT date it is: it gets
/// the document as numbered lines and answers with line numbers and dates.
/// The days' text is then cut from the original document here, so the
/// AI can't reword, shorten, drop or invent anything someone wrote. Long
/// documents go in parts; each part is told which day was in progress.
/// </summary>
public static class AiImportStructurer
{
    public const int MaxChars = 400_000, ChunkChars = 6_000;

    public static string SystemPrompt(int? year) =>
        "You find where each day's entry begins in a personal journal document. The document is given as numbered lines " +
        "(blank lines are left out). Reply with JSON only: {\"days\":[{\"line\":number,\"date\":\"YYYY-MM-DD\",\"end\":\"YYYY-MM-DD\",\"heading\":boolean}]}, " +
        "one item per entry, in order: \"line\" is the first line of that entry, \"date\" is its date, and \"heading\" " +
        "is true when that line holds only the date or a title for the entry (so it can be left out of the entry's text). " +
        "When an entry gives only a month, write \"date\" as YYYY-MM; only a year, YYYY. When it covers a range of days, " +
        "\"date\" is the first day and \"end\" the last; otherwise leave \"end\" out. " +
        "Rules: use only dates the document states or clearly implies (\"the next day\" after a dated entry counts). " +
        (year is { } y
            ? $"When a date has no year, use {y} unless nearby entries clearly say otherwise. "
            : "When a date has no year, take it from nearby entries or headings. ") +
        "Never invent days. If text continues a day from an earlier part, don't start a new day for it. " +
        "If two entries are for the same date, list both. Do not copy any of the document's text into your reply.";

    /// <summary>The document as numbered lines, split into parts of about <see cref="ChunkChars"/> characters (blank lines skipped, numbers kept).</summary>
    public static List<(int first, int last, string text)> Chunks(string[] lines, int chunkChars = ChunkChars)
    {
        var chunks = new List<(int, int, string)>();
        var sb = new StringBuilder();
        var first = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            var line = lines[i].Length > 1000 ? lines[i][..1000] + "…" : lines[i];
            if (sb.Length > 0 && sb.Length + line.Length > chunkChars)
            {
                chunks.Add((first, i - 1, sb.ToString()));
                sb.Clear();
                first = -1;
            }
            if (first < 0) first = i;
            sb.Append(i + 1).Append("| ").Append(line).Append('\n');
        }
        if (sb.Length > 0) chunks.Add((first, lines.Length - 1, sb.ToString()));
        return chunks;
    }

    /// <summary>Where an entry begins (0-based line), when it is, whether that line is its heading, and the last day of a range (if one was given).</summary>
    public record Start(int Line, DateOnly Date, bool Heading, DatePrecision Precision = DatePrecision.Day, DateOnly? End = null)
    {
        public Period Period => new(Date, Precision);
    }

    /// <summary>Reads the AI's answer for one part, keeping only starts on real lines inside that part with sensible dates. Line numbers are 0-based here.</summary>
    public static List<Start> ParseReply(string reply, int first, int last)
    {
        var starts = new List<Start>();
        if (AiClient.ExtractJson(reply)?["days"] is not JsonArray days) return starts;
        foreach (var d in days)
        {
            if (d is not JsonObject o) continue;
            int? line = o["line"] is JsonValue lv && lv.TryGetValue<int>(out var l) ? l
                : o["line"] is JsonValue ls && ls.TryGetValue<string>(out var lstr) && int.TryParse(lstr, out var l2) ? l2 : null;
            if (line is null || line - 1 < first || line - 1 > last) continue;
            if (o["date"] is not JsonValue dv || !dv.TryGetValue<string>(out var ds) || !Period.TryParse(ds, out var period)) continue;
            DateOnly? end = null;
            if (period.IsDay && o["end"] is JsonValue ev && ev.TryGetValue<string>(out var es) && Period.TryParse(es, out var ep) && ep.IsDay && ep.Start > period.Start)
                end = ep.Start;
            var heading = o["heading"] is JsonValue hv && hv.TryGetValue<bool>(out var h) && h;
            starts.Add(new Start(line.Value - 1, period.Start, heading, period.Precision, end));
        }
        return starts;
    }

    /// <summary>Cuts the original lines into days at the given starts.</summary>
    public static AiStructureResult Segment(string[] lines, IEnumerable<Start> starts, List<string> warnings)
    {
        var ordered = starts.GroupBy(s => s.Line).Select(g => g.First()).OrderBy(s => s.Line).ToList();
        var entries = new List<ImportedEntry>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var s = ordered[i];
            var end = i + 1 < ordered.Count ? ordered[i + 1].Line : lines.Length;
            var from = s.Heading ? s.Line + 1 : s.Line;
            var when = When(s, s.Heading ? lines[s.Line] : null);
            if (JournalImport.Section(when, lines[Math.Min(from, end)..end].ToList()) is { } e) entries.Add(e);
        }
        var before = string.Join("\n", lines[..(ordered.Count > 0 ? ordered[0].Line : lines.Length)]).Trim();
        return new AiStructureResult(JournalImport.Merge(entries), before.Length > 0 ? before + "\n" : null, warnings);
    }

    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    /// <summary>
    /// The date, title and review note for an entry the AI found. Month and year
    /// entries, and ranges (dated to the month or year that holds them), are
    /// marked for review; a heading line gives a month or year entry its title.
    /// </summary>
    public static HeadingDate When(Start s, string? headingLine)
    {
        var heading = headingLine?.Trim().TrimStart('#').Trim().Trim('*', '_').Trim();
        string? TitleFrom()
        {
            if (string.IsNullOrEmpty(heading)) return null;
            if (JournalImport.ParseHeading(heading) is { } h) return h.Period.IsDay ? null : h.Title;
            var t = EntryService.NormalizeTitle(heading);
            return t.Length > 0 ? t : null;
        }
        if (s.End is { } last)
        {
            var p = s.Date.Year == last.Year && s.Date.Month == last.Month ? Period.Month(s.Date.Year, s.Date.Month) : Period.Year(s.Date.Year);
            var range = $"{s.Date.ToString("MMMM d, yyyy", En)} – {last.ToString("MMMM d, yyyy", En)}";
            var title = TitleFrom() ?? (string.IsNullOrEmpty(heading) ? range : EntryService.NormalizeTitle(heading));
            return new HeadingDate(p, title, $"This entry covers {range}, so it's dated to {p.Label}. Choose a day if you'd rather.");
        }
        if (s.Precision == DatePrecision.Day) return new HeadingDate(s.Period, null, null);
        return new HeadingDate(s.Period, TitleFrom(),
            s.Precision == DatePrecision.Month ? "Only a month and year were found for this entry." : "Only a year was found for this entry.");
    }

    /// <summary>Asks the AI, part by part, where the days are; <paramref name="progress"/> gets (parts done, parts).</summary>
    public static async Task<AiStructureResult> StructureAsync(IAiClient ai, string markdown, int? year, Action<int, int>? progress, CancellationToken ct)
    {
        var text = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.Length > MaxChars)
            throw new ImportFormatException($"That document is too long for the AI to sort out in one go (over {MaxChars:N0} characters). Split it into smaller files.");
        var lines = text.Split('\n');
        var chunks = Chunks(lines);
        if (chunks.Count == 0) throw new ImportFormatException("That document has no text in it.");

        var starts = new List<Start>();
        var warnings = new List<string>();
        progress?.Invoke(0, chunks.Count);
        for (var c = 0; c < chunks.Count; c++)
        {
            ct.ThrowIfCancellationRequested();
            var (first, last, part) = chunks[c];
            var inProgress = starts.Count > 0 ? $"The entry in progress when this part begins: {starts[^1].Period.Key}." : "No entry has started yet.";
            var reply = await ai.ChatAsync(
            [
                new ChatMessage("system", SystemPrompt(year)),
                new ChatMessage("user", $"Part {c + 1} of {chunks.Count}. {inProgress}\n\n{part}"),
            ], json: true, ct);
            var found = ParseReply(reply, first, last);
            if (found.Count == 0 && AiClient.ExtractJson(reply) is null)
                warnings.Add($"The AI's answer for lines {first + 1}–{last + 1} couldn't be read, so that text was added to the day before it. Check it below.");
            starts.AddRange(found);
            progress?.Invoke(c + 1, chunks.Count);
        }
        if (starts.Count == 0) warnings.Add("The AI didn't find any dated entries. Give the text a date below, or add dates to the document.");
        return Segment(lines, starts, warnings);
    }
}
