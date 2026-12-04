using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Journal.Services.Formats;

public record ImportedEntry(DateOnly Date, string Markdown, List<string> Tags, string? Summary);

public record ImportParseResult(List<ImportedEntry> Entries, List<string> Warnings);

/// <summary>
/// Reads journal files: Markdown, plain text, Word, a zip of any of those, or
/// this app's JSON export. Days are found from date headings ("# Wednesday,
/// December 2, 2026", "## 2026-12-02", a date line underlined with ===),
/// front matter (date:), or a date in the file name; a file with no dates at
/// all goes to <c>defaultDate</c>. Days that appear twice are joined.
/// </summary>
public static partial class JournalImport
{
    public const long MaxZipBytes = 200L * 1024 * 1024, MaxFileBytes = 20L * 1024 * 1024;
    public const int MaxEntries = 50_000, MaxZipFiles = 20_000;

    public static ImportParseResult Parse(string fileName, Stream content, DateOnly? defaultDate)
    {
        var warnings = new List<string>();
        var entries = new List<ImportedEntry>();
        ParseFile(fileName, content, defaultDate, entries, warnings, insideZip: false);
        return new ImportParseResult(Merge(entries), warnings);
    }

    private static void ParseFile(string fileName, Stream content, DateOnly? defaultDate, List<ImportedEntry> entries, List<string> warnings, bool insideZip)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var nameDate = DateFromFileName(fileName);
        switch (ext)
        {
            case ".zip" when !insideZip:
                ParseZip(content, defaultDate, entries, warnings);
                break;
            case ".json":
                entries.AddRange(ParseJson(ReadText(content), fileName));
                break;
            case ".md" or ".markdown" or ".mdown":
                entries.AddRange(ParseMarkdown(ReadText(content), nameDate ?? defaultDate, fileName, warnings));
                break;
            case ".txt" or ".text":
                entries.AddRange(ParsePlainText(ReadText(content), nameDate ?? defaultDate, fileName, warnings));
                break;
            case ".docx":
                string md;
                try
                {
                    using var copy = new MemoryStream();
                    content.CopyTo(copy);
                    copy.Position = 0;
                    md = DocxReader.ToMarkdown(copy);
                }
                catch (Exception ex) when (ex is InvalidDataException or System.IO.FileFormatException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException or System.Xml.XmlException)
                {
                    warnings.Add($"{fileName}: couldn't be read as a Word document.");
                    return;
                }
                entries.AddRange(ParseMarkdown(md, nameDate ?? defaultDate, fileName, warnings));
                break;
            case ".doc":
                warnings.Add($"{fileName}: old .doc files aren't supported — open it in Word and save as .docx.");
                break;
            default:
                if (!insideZip) throw new ImportFormatException("Choose a .md, .txt, .docx, .zip or .json file.");
                break;   // other files in a zip (images…) are skipped quietly
        }
    }

    private static void ParseZip(Stream content, DateOnly? defaultDate, List<ImportedEntry> entries, List<string> warnings)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(content, ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new ImportFormatException("That zip file is damaged or isn't a zip file."); }
        using (zip)
        {
            long total = 0;
            var files = zip.Entries.Where(e => e.Length > 0 && !e.FullName.EndsWith('/')
                && !e.FullName.Split('/').Any(p => p.StartsWith('.') || p == "__MACOSX")).ToList();
            if (files.Count > MaxZipFiles) throw new ImportFormatException($"That zip has more than {MaxZipFiles:N0} files.");
            foreach (var f in files.OrderBy(f => f.FullName, StringComparer.Ordinal))
            {
                total += f.Length;
                if (f.Length > MaxFileBytes) { warnings.Add($"{f.FullName}: skipped (larger than 20 MB)."); continue; }
                if (total > MaxZipBytes) throw new ImportFormatException("That zip unpacks to more than 200 MB.");
                using var s = f.Open();
                using var buffer = new MemoryStream();
                s.CopyTo(buffer);
                buffer.Position = 0;
                try { ParseFile(f.FullName, buffer, defaultDate, entries, warnings, insideZip: true); }
                catch (ImportFormatException ex) { warnings.Add($"{f.FullName}: {ex.Message}"); }
            }
        }
    }

    private static string ReadText(Stream s)
    {
        using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().Replace("\r\n", "\n").Replace('\r', '\n');
    }

    // ── JSON (this app's export) ─────────────────────────────────────────────
    private static IEnumerable<ImportedEntry> ParseJson(string json, string fileName)
    {
        JsonExport? doc;
        try { doc = JsonSerializer.Deserialize<JsonExport>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch (JsonException) { throw new ImportFormatException($"{fileName} isn't a journal JSON export."); }
        if (doc?.Format != JsonExport.FormatName || doc.Entries is null)
            throw new ImportFormatException($"{fileName} isn't a journal JSON export.");
        foreach (var e in doc.Entries)
        {
            if (!DateOnly.TryParseExact(e.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            yield return new ImportedEntry(d, e.Content ?? "", e.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? [], e.Summary);
        }
    }

    // ── Markdown ─────────────────────────────────────────────────────────────
    [GeneratedRegex(@"^(#{1,6})[ \t]+(.*?)[ \t]*#*[ \t]*$")] private static partial Regex AtxHeading();
    [GeneratedRegex(@"^(=+|-+)[ \t]*$")] private static partial Regex SetextUnderline();
    [GeneratedRegex(@"^(```|~~~)")] private static partial Regex Fence();

    public static List<ImportedEntry> ParseMarkdown(string text, DateOnly? fallbackDate, string fileName, List<string> warnings)
    {
        var (frontDate, frontTags, frontSummary, body) = FrontMatter(text);
        var lines = body.Split('\n');
        var sections = new List<(DateOnly date, List<string> lines)>();
        var preamble = new List<string>();
        var inFence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (Fence().IsMatch(line.TrimStart())) inFence = !inFence;
            DateOnly? boundary = null;
            var skipNext = false;
            if (!inFence)
            {
                var atx = AtxHeading().Match(line);
                if (atx.Success) boundary = ParseDateHeading(StripInlineMarks(atx.Groups[2].Value));
                else if (i + 1 < lines.Length && line.Trim().Length > 0 && SetextUnderline().IsMatch(lines[i + 1])
                         && (i == 0 || lines[i - 1].Trim().Length == 0))
                {
                    boundary = ParseDateHeading(StripInlineMarks(line));
                    skipNext = boundary is not null;
                }
                else if (line.StartsWith("**") && line.TrimEnd().EndsWith("**") && (i == 0 || lines[i - 1].Trim().Length == 0))
                    boundary = ParseDateHeading(StripInlineMarks(line));
            }
            if (boundary is { } d)
            {
                sections.Add((d, []));
                if (skipNext) i++;
                continue;
            }
            if (sections.Count == 0) preamble.Add(line);
            else sections[^1].lines.Add(line);
        }

        var result = new List<ImportedEntry>();
        if (sections.Count == 0)
        {
            var date = frontDate ?? fallbackDate;
            if (date is null) throw new ImportFormatException($"No dates were found in {Path.GetFileName(fileName)}. Choose the day it belongs to and try again.");
            var (tags, summary, content) = SectionMeta(preamble);
            result.Add(new ImportedEntry(date.Value, content, frontTags.Concat(tags).ToList(), frontSummary ?? summary));
            return result;
        }

        var pre = string.Join("\n", preamble).Trim();
        if (pre.Length > 0 && !IsTitleOnly(pre))
            warnings.Add($"{Path.GetFileName(fileName)}: text before the first date was skipped (“{Shorten(pre)}”).");
        foreach (var (date, sectionLines) in sections)
        {
            var (tags, summary, content) = SectionMeta(sectionLines);
            result.Add(new ImportedEntry(date, content, tags, summary));
        }
        return result;
    }

    // ── Plain text ───────────────────────────────────────────────────────────
    public static List<ImportedEntry> ParsePlainText(string text, DateOnly? fallbackDate, string fileName, List<string> warnings)
    {
        var lines = text.Split('\n');
        var sections = new List<(DateOnly date, List<string> lines)>();
        var preamble = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var startOfBlock = i == 0 || lines[i - 1].Trim().Length == 0 || SetextUnderline().IsMatch(lines[i - 1]);
            var nextEndsBlock = i + 1 >= lines.Length || lines[i + 1].Trim().Length == 0 || SetextUnderline().IsMatch(lines[i + 1]);
            if (startOfBlock && nextEndsBlock && line.Trim().Length is > 0 and < 60 && ParseDateHeading(line) is { } d)
            {
                sections.Add((d, []));
                if (i + 1 < lines.Length && SetextUnderline().IsMatch(lines[i + 1])) i++;
                continue;
            }
            if (sections.Count == 0) preamble.Add(line);
            else sections[^1].lines.Add(line);
        }
        if (sections.Count == 0)
        {
            var date = fallbackDate ?? throw new ImportFormatException($"No dates were found in {Path.GetFileName(fileName)}. Choose the day it belongs to and try again.");
            var (tags, summary, content) = SectionMeta(preamble, plain: true);
            return [new ImportedEntry(date, content, tags, summary)];
        }
        var pre = string.Join("\n", preamble).Trim();
        if (pre.Length > 0 && !IsTitleOnly(pre))
            warnings.Add($"{Path.GetFileName(fileName)}: text before the first date was skipped (“{Shorten(pre)}”).");
        return sections.Select(s => { var (t, sum, c) = SectionMeta(s.lines, plain: true); return new ImportedEntry(s.date, c, t, sum); }).ToList();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────
    [GeneratedRegex(@"^\s*[*_]?\s*Tags:\s*(.+?)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex TagsLine();
    [GeneratedRegex(@"^\s*(?:>\s*)?[*_]{0,2}\s*(?:AI\s+)?Summary:?\s*[*_]{0,2}:?\s*(.+?)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex SummaryLine();

    /// <summary>One day from its Markdown lines (with any "Tags:" / "Summary:" lines at the top read as such).</summary>
    public static ImportedEntry Day(DateOnly date, List<string> lines)
    {
        var (tags, summary, content) = SectionMeta(lines);
        return new ImportedEntry(date, content, tags, summary);
    }

    /// <summary>Reads the labelled "Tags:" / "Summary:" lines at the top of a day, returning the rest as Markdown.</summary>
    private static (List<string> tags, string? summary, string content) SectionMeta(List<string> lines, bool plain = false)
    {
        var tags = new List<string>();
        string? summary = null;
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) { i++; continue; }
            var t = TagsLine().Match(line);
            if (t.Success && tags.Count == 0)
            {
                tags.AddRange(Unescape(t.Groups[1].Value).Split(new[] { ',', '#' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(x => x.Length > 0));
                i++;
                continue;
            }
            var s = SummaryLine().Match(line);
            if (s.Success && summary is null && line.Contains("ummary:", StringComparison.OrdinalIgnoreCase))
            {
                summary = Unescape(s.Groups[1].Value).Trim().TrimEnd('*', '_').Trim();
                i++;
                continue;
            }
            break;
        }
        var rest = string.Join("\n", lines.Skip(i)).Trim();
        var content = plain ? MarkdownText.FromPlainText(rest) : (rest.Length == 0 ? "" : rest + "\n");
        return (tags, summary, content);
    }

    private static string Unescape(string s) => EscapedChar().Replace(s, "$1").Replace("&amp;", "&").Replace("&lt;", "<");
    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!~<>|])")] private static partial Regex EscapedChar();

    private static (DateOnly? date, List<string> tags, string? summary, string body) FrontMatter(string text)
    {
        if (!text.StartsWith("---\n")) return (null, [], null, text);
        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) return (null, [], null, text);
        var yaml = text[4..end];
        var bodyStart = text.IndexOf('\n', end + 4);
        var body = bodyStart < 0 ? "" : text[(bodyStart + 1)..];
        DateOnly? date = null;
        var tags = new List<string>();
        string? summary = null;
        string? listKey = null;
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (listKey == "tags" && line.TrimStart().StartsWith("- ")) { tags.Add(YamlScalar(line.TrimStart()[2..])); continue; }
            listKey = null;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "date" or "created" or "day":
                    date ??= ParseDateHeading(YamlScalar(value).Split('T', ' ')[0]) ?? ParseDateHeading(YamlScalar(value));
                    break;
                case "tags" or "keywords":
                    if (value.Length == 0) listKey = "tags";
                    else tags.AddRange(value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(YamlScalar));
                    break;
                case "summary":
                    summary = YamlScalar(value);
                    break;
            }
        }
        return (date, tags.Where(t => t.Length > 0).ToList(), string.IsNullOrWhiteSpace(summary) ? null : summary, body);
    }

    private static string YamlScalar(string v)
    {
        v = v.Trim();
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(v) ?? ""; } catch (JsonException) { return v[1..^1]; }
        }
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1].Replace("''", "'");
        return v;
    }

    private static string StripInlineMarks(string s) => Unescape(s.Replace("**", "").Replace("__", "").Replace("*", "").Replace("_", " ")).Trim();

    private static bool IsTitleOnly(string pre)
    {
        var lines = pre.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length <= 3 && lines.All(l => l.Length < 120);
    }

    private static string Shorten(string s) { s = s.Replace('\n', ' '); return s.Length <= 60 ? s : s[..57] + "…"; }

    [GeneratedRegex(@"(\d{4})[-_.](\d{2})[-_.](\d{2})")] private static partial Regex IsoInName();

    public static DateOnly? DateFromFileName(string fileName)
    {
        var m = IsoInName().Match(Path.GetFileName(fileName));
        if (!m.Success) return null;
        return DateOnly.TryParseExact($"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy/M/d", "yyyy.MM.dd", "yyyyMMdd",
        "MMMM d yyyy", "MMM d yyyy", "d MMMM yyyy", "d MMM yyyy",
        "M/d/yyyy", "MM/dd/yyyy", "M-d-yyyy", "MM-dd-yyyy",
        "yyyy MMMM d", "MMMM d, yyyy", "MMM. d yyyy",
    ];
    [GeneratedRegex(@"\b(monday|tuesday|wednesday|thursday|friday|saturday|sunday|mon|tue|tues|wed|thu|thur|thurs|fri|sat|sun)\b\.?", RegexOptions.IgnoreCase)]
    private static partial Regex Weekday();
    [GeneratedRegex(@"(\d{1,2})(st|nd|rd|th)\b", RegexOptions.IgnoreCase)] private static partial Regex Ordinal();

    /// <summary>
    /// The date a heading names, if the heading is just a date (with an optional
    /// weekday): "Wednesday, December 2, 2026", "2026-12-02 · Wed", "Dec 2nd, 2026",
    /// "12/2/2026". Text that merely mentions a date isn't a heading date.
    /// </summary>
    public static DateOnly? ParseDateHeading(string heading)
    {
        var s = heading.Trim();
        if (s.Length is 0 or > 60) return null;
        s = Weekday().Replace(s, " ");
        s = Ordinal().Replace(s, "$1");
        s = Regex.Replace(s, @"[·•|()\[\]—–]", " ");
        s = Regex.Replace(s, @"\s+-\s+|,", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim().Trim('-', ':', '.').Trim();
        if (s.Length == 0) return null;
        var en = CultureInfo.GetCultureInfo("en-US");
        if (DateOnly.TryParseExact(s, DateFormats, en, DateTimeStyles.AllowWhiteSpaces, out var d) && d.Year is > 1800 and < 2300)
            return d;
        return null;
    }

    /// <summary>Joins entries for the same day (in file order) and sorts by date.</summary>
    public static List<ImportedEntry> Merge(List<ImportedEntry> entries)
    {
        if (entries.Count > MaxEntries) throw new ImportFormatException($"That import has more than {MaxEntries:N0} days.");
        return entries.GroupBy(e => e.Date).OrderBy(g => g.Key).Select(g =>
        {
            var parts = g.Select(e => e.Markdown.Trim()).Where(m => m.Length > 0).ToList();
            var tags = g.SelectMany(e => e.Tags).Select(t => t.Trim()).Where(t => t.Length > 0)
                .DistinctBy(t => t.ToLowerInvariant()).ToList();
            var summary = g.Select(e => e.Summary).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            return new ImportedEntry(g.Key, parts.Count == 0 ? "" : string.Join("\n\n", parts) + "\n", tags, summary);
        }).ToList();
    }
}

public class ImportFormatException(string message) : Exception(message);
