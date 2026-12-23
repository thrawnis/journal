using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Journal.Models;

namespace Journal.Services.Formats;

/// <summary>
/// One entry read from a file: a day, or a range, month or year entry (with an
/// optional title; a range ends on <c>End</c>). <c>Note</c> says why the review
/// screen should point it out (a heading with only part of a date). <c>Ref</c> is the
/// review screen's own name for the entry (JSON only), handed back with what the import does with it.
/// </summary>
public record ImportedEntry(DateOnly Date, string Markdown, List<string> Tags, string? Summary,
    DatePrecision Precision = DatePrecision.Day, string? Title = null, string? Note = null, bool Starred = false, int? Mood = null,
    List<JournalRef>? Journals = null, DateOnly? End = null, string? Ref = null, List<ImportedPhoto>? Photos = null, bool Blurred = false,
    List<ImportedVoiceNote>? VoiceNotes = null)
{
    public Period Period => Precision == DatePrecision.Range && End is { } end ? new(Date, Precision, end) : new(Date, Precision == DatePrecision.Range ? DatePrecision.Day : Precision);
}

/// <summary>What a heading says about when: the period, a title for month and year entries, and a note for the review screen.</summary>
public record HeadingDate(Period Period, string? Title, string? Note);

/// <summary>Templates come only from a JSON export (where they're kept).</summary>
public record ImportParseResult(List<ImportedEntry> Entries, List<string> Warnings, List<JsonTemplate>? Templates = null);

/// <summary>
/// Reads journal files: Markdown, plain text, Word, a zip of any of those, or
/// this app's JSON export. Days are found from date headings ("# Wednesday,
/// December 2, 2026", "## 2026-12-02", a date line underlined with ===),
/// front matter (date:), or a date in the file name; a file with no dates at
/// all goes to <c>defaultDate</c>. A date that appears twice gives two entries
/// (a day can have several). Headings with a range of dates ("June 1–5, 2019 —
/// Trip") become range entries; with only a month or year ("June 2019", "2019 —
/// Moving house") or a season, month or year entries, marked for review.
/// </summary>
public static partial class JournalImport
{
    public const long MaxZipBytes = 200L * 1024 * 1024, MaxFileBytes = 20L * 1024 * 1024;
    public const int MaxEntries = 50_000, MaxZipFiles = 20_000;

    public static ImportParseResult Parse(string fileName, Stream content, DateOnly? defaultDate)
    {
        var warnings = new List<string>();
        var entries = new List<ImportedEntry>();
        var templates = new List<JsonTemplate>();
        ParseFile(fileName, content, defaultDate, entries, warnings, insideZip: false, templates: templates);
        return new ImportParseResult(Merge(entries), warnings, templates.Count > 0 ? templates : null);
    }

    private static void ParseFile(string fileName, Stream content, DateOnly? defaultDate, List<ImportedEntry> entries, List<string> warnings, bool insideZip,
        Func<string, string, byte[]?>? resolve = null, List<JsonTemplate>? templates = null)
    {
        var before = entries.Count;
        ParseOne(fileName, content, defaultDate, entries, warnings, insideZip, resolve, templates);
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is ".json" or ".zip") return;
        for (var i = before; i < entries.Count; i++)
        {
            var e = entries[i];
            // Plain text and Word say how many voice notes there were, in a line that isn't writing.
            e = e with { Markdown = VoiceLines.WithoutNote(e.Markdown) };
            if (ext is ".txt" or ".text") { entries[i] = e with { Markdown = PhotosNote().Replace(e.Markdown, "").TrimEnd() + (e.Markdown.Length > 0 ? "\n" : "") }; continue; }
            // Photos and voice notes written into the text (or, in a zip, files it links to) become the entry's own.
            var (md, photos) = PhotoLines.Extract(e.Markdown, resolve is null ? null : src => resolve(fileName, src));
            var (md2, voices) = VoiceLines.Extract(md, resolve is null ? null : src => resolve(fileName, src));
            entries[i] = e with
            {
                Markdown = md2,
                Photos = photos.Count > 0 ? [.. e.Photos ?? [], .. photos] : e.Photos,
                VoiceNotes = voices.Count > 0 ? [.. e.VoiceNotes ?? [], .. voices] : e.VoiceNotes,
            };
        }
    }

    /// <summary>The line a plain-text export puts where an entry's photos were (it can't hold them).</summary>
    [GeneratedRegex(@"(?m)^[ \t]*Photos: \d+ \(not in plain-text exports[^\n]*\)[ \t]*$\n?")] private static partial Regex PhotosNote();

    private static void ParseOne(string fileName, Stream content, DateOnly? defaultDate, List<ImportedEntry> entries, List<string> warnings, bool insideZip,
        Func<string, string, byte[]?>? resolve, List<JsonTemplate>? templates = null)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var nameDate = DateFromFileName(fileName);
        switch (ext)
        {
            case ".zip" when !insideZip:
                ParseZip(content, defaultDate, entries, warnings);
                break;
            case ".json":
                entries.AddRange(ParseJson(ReadText(content), fileName, templates));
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
            // Pictures and recordings the entries link to ("photos/2019-06-01-1.jpg", "voice/2019-06-01-1.webm", relative to the entry's file).
            var byPath = files.Where(f => Path.GetExtension(f.FullName).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webm" or ".ogg" or ".m4a" or ".mp3" or ".wav")
                .GroupBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            byte[]? Resolve(string from, string src)
            {
                var dir = Path.GetDirectoryName(from)?.Replace('\\', '/') ?? "";
                var parts = new List<string>(dir.Length == 0 ? [] : dir.Split('/'));
                foreach (var part in Uri.UnescapeDataString(src).Replace('\\', '/').Split('/'))
                {
                    if (part is "" or ".") continue;
                    if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
                    parts.Add(part);
                }
                if (!byPath.TryGetValue(string.Join('/', parts), out var f) || f.Length > MaxFileBytes) return null;
                using var s = f.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
            // By name without the extension, numbers compared as numbers: "2019-06-01.md", then "2019-06-01 (2).md", … "(10)".
            static string Order(string name) => Regex.Replace(name[..^Path.GetExtension(name).Length], @"\d+", m => m.Value.PadLeft(10, '0'));
            foreach (var f in files.OrderBy(f => Order(f.FullName), StringComparer.Ordinal))
            {
                total += f.Length;
                if (f.Length > MaxFileBytes) { warnings.Add($"{f.FullName}: skipped (larger than 20 MB)."); continue; }
                if (total > MaxZipBytes) throw new ImportFormatException("That zip unpacks to more than 200 MB.");
                if (byPath.ContainsKey(f.FullName)) continue;   // pictures and recordings are read when an entry links to them
                using var s = f.Open();
                using var buffer = new MemoryStream();
                s.CopyTo(buffer);
                buffer.Position = 0;
                try { ParseFile(f.FullName, buffer, defaultDate, entries, warnings, insideZip: true, Resolve); }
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
    private static List<ImportedEntry> ParseJson(string json, string fileName, List<JsonTemplate>? templates)
    {
        JsonExport? doc;
        try { doc = JsonSerializer.Deserialize<JsonExport>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch (JsonException) { throw new ImportFormatException($"{fileName} isn't a journal JSON export."); }
        if (doc?.Format != JsonExport.FormatName || doc.Entries is null)
            throw new ImportFormatException($"{fileName} isn't a journal JSON export.");
        foreach (var t in doc.Templates ?? [])
            if (!string.IsNullOrWhiteSpace(t?.Name) && t.Name.Trim().Length <= 80 && (t.Content ?? "").Length <= 20_000)
                templates?.Add(new JsonTemplate(t.Name.Trim(), t.Content ?? ""));
        return [.. JsonEntries(doc)];
    }

    private static IEnumerable<ImportedEntry> JsonEntries(JsonExport doc)
    {
        foreach (var e in doc.Entries)
        {
            if (!Period.TryParse(e.Date, out var p)) continue;
            var title = p.IsDay ? "" : EntryService.NormalizeTitle(e.Title);
            yield return new ImportedEntry(p.Start, e.Content ?? "", e.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? [], e.Summary,
                p.Precision, title.Length > 0 ? title : null, Starred: e.Starred == true, Mood: p.IsDay ? ValidMood(e.Mood) : null,
                Journals: CleanJournals(e.Journals), End: p.RangeEnd, Ref: e.Ref is { Length: > 0 and <= 40 } r ? r : null,
                Photos: e.Photos?.Select(ph => PhotoLines.FromDataUrl(ph?.Image) is { } img ? new ImportedPhoto(img, PhotoLines.FromDataUrl(ph!.Thumb)) : null)
                    .OfType<ImportedPhoto>().ToList() is { Count: > 0 } ps ? ps : null, Blurred: e.Blurred == true,
                VoiceNotes: e.VoiceNotes?.Select(v => VoiceLines.FromDataUrl(v?.Audio) is { } audio ? new ImportedVoiceNote(audio, Math.Clamp(v!.Seconds ?? 0, 0, 86_400)) : null)
                    .OfType<ImportedVoiceNote>().ToList() is { Count: > 0 } vs ? vs : null);
        }
    }

    // ── Markdown ─────────────────────────────────────────────────────────────
    [GeneratedRegex(@"^(#{1,6})[ \t]+(.*?)[ \t]*#*[ \t]*$")] private static partial Regex AtxHeading();
    [GeneratedRegex(@"^(=+|-+)[ \t]*$")] private static partial Regex SetextUnderline();
    [GeneratedRegex(@"^(```|~~~)")] private static partial Regex Fence();

    public static List<ImportedEntry> ParseMarkdown(string text, DateOnly? fallbackDate, string fileName, List<string> warnings)
    {
        var (frontDate, frontTitle, frontTags, frontSummary, frontStarred, frontMood, frontJournals, body) = FrontMatter(text);
        var frontBlurred = body.Length != text.Length && FrontBlurred().IsMatch(text[..(text.Length - body.Length)]);
        var lines = body.Split('\n');
        var sections = new List<(HeadingDate when, List<string> lines)>();
        var preamble = new List<string>();
        var inFence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (Fence().IsMatch(line.TrimStart())) inFence = !inFence;
            HeadingDate? boundary = null;
            var skipNext = false;
            if (!inFence)
            {
                var atx = AtxHeading().Match(line);
                if (atx.Success) boundary = ParseHeading(atx.Groups[2].Value);
                else if (i + 1 < lines.Length && line.Trim().Length > 0 && SetextUnderline().IsMatch(lines[i + 1])
                         && (i == 0 || lines[i - 1].Trim().Length == 0))
                {
                    boundary = ParseHeading(line);
                    skipNext = boundary is not null;
                }
                else if (line.StartsWith("**") && line.TrimEnd().EndsWith("**") && (i == 0 || lines[i - 1].Trim().Length == 0))
                    boundary = ParseHeading(line);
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
            var when = frontDate ?? (fallbackDate is { } fd ? new HeadingDate(Period.Day(fd), null, null) : null);
            if (when is null) throw new ImportFormatException($"No dates were found in {Path.GetFileName(fileName)}. Choose the day it belongs to and try again.");
            var m = SectionMeta(preamble);
            var title = when.Period.IsDay ? null : frontTitle ?? when.Title;
            result.Add(new ImportedEntry(when.Period.Start, m.Content, frontTags.Concat(m.Tags).ToList(), frontSummary ?? m.Summary, when.Period.Precision, title, when.Note,
                frontStarred || m.Starred, when.Period.IsDay ? frontMood ?? m.Mood : null, JournalNames(frontJournals.Concat(m.Journals)), when.Period.RangeEnd,
                Blurred: frontBlurred || m.Blurred));
            return result;
        }

        var pre = string.Join("\n", preamble).Trim();
        if (pre.Length > 0 && !IsTitleOnly(pre))
            warnings.Add($"{Path.GetFileName(fileName)}: text before the first date was skipped (“{Shorten(pre)}”).");
        foreach (var (when, sectionLines) in sections)
            if (Section(when, sectionLines) is { } e) result.Add(e);
        return result;
    }

    // ── Plain text ───────────────────────────────────────────────────────────
    public static List<ImportedEntry> ParsePlainText(string text, DateOnly? fallbackDate, string fileName, List<string> warnings)
    {
        var lines = text.Split('\n');
        var sections = new List<(HeadingDate when, List<string> lines)>();
        var preamble = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var startOfBlock = i == 0 || lines[i - 1].Trim().Length == 0 || SetextUnderline().IsMatch(lines[i - 1]);
            var nextEndsBlock = i + 1 >= lines.Length || lines[i + 1].Trim().Length == 0 || SetextUnderline().IsMatch(lines[i + 1]);
            if (startOfBlock && nextEndsBlock && line.Trim().Length is > 0 and < 260 && ParseHeading(line, markdown: false) is { } d)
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
            var m = SectionMeta(preamble, plain: true);
            return [new ImportedEntry(date, m.Content, m.Tags, m.Summary, Starred: m.Starred, Mood: m.Mood, Journals: JournalNames(m.Journals), Blurred: m.Blurred)];
        }
        var pre = string.Join("\n", preamble).Trim();
        if (pre.Length > 0 && !IsTitleOnly(pre))
            warnings.Add($"{Path.GetFileName(fileName)}: text before the first date was skipped (“{Shorten(pre)}”).");
        return sections.Select(s => Section(s.when, s.lines, plain: true)).OfType<ImportedEntry>().ToList();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────
    [GeneratedRegex(@"^\s*[*_]?\s*Tags:\s*(.+?)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex TagsLine();
    [GeneratedRegex(@"^\s*[*_]?\s*Journals?:\s*(.+?)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex JournalsLine();

    /// <summary>Journals with usable names (tidied like tags), once each; a color that isn't one of ours is dropped.</summary>
    public static List<JournalRef>? CleanJournals(IEnumerable<JournalRef?>? journals)
    {
        var list = (journals ?? []).OfType<JournalRef>()
            .Select(j => new JournalRef(TagService.Normalize(j.Name), Models.Journals.ValidColor(j.Color)))
            .Where(j => j.Name.Length > 0).DistinctBy(j => j.Name.ToLowerInvariant()).ToList();
        return list.Count == 0 ? null : list;
    }
    private static List<JournalRef>? JournalNames(IEnumerable<string> names) => CleanJournals(names.Select(n => new JournalRef(n)));
    [GeneratedRegex(@"^\s*[*_]?\s*Starred:\s*(?:yes|true|★)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex StarredLine();
    [GeneratedRegex(@"^\s*[*_]?\s*Blurred:\s*(?:yes|true)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex BlurredLine();
    [GeneratedRegex(@"^(?:blurred|sensitive):\s*[""']?(?:true|yes)[""']?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex FrontBlurred();
    [GeneratedRegex(@"^\s*[*_]?\s*Mood:\s*([1-5])\s*(?:(?:\\?/|out of)\s*5)?\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex MoodLine();
    [GeneratedRegex(@"^\s*(?:>\s*)?[*_]{0,2}\s*(?:AI\s+)?Summary:?\s*[*_]{0,2}:?\s*(.+?)\s*[*_]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex SummaryLine();

    /// <summary>One day from its Markdown lines (with any "Tags:" / "Summary:" / "Starred:" / "Mood:" lines at the top read as such).</summary>
    public static ImportedEntry Day(DateOnly date, List<string> lines)
    {
        var m = SectionMeta(lines);
        return new ImportedEntry(date, m.Content, m.Tags, m.Summary, Starred: m.Starred, Mood: m.Mood, Journals: JournalNames(m.Journals), Blurred: m.Blurred);
    }

    public static int? ValidMood(int? m) => m is >= EntryService.MinMood and <= EntryService.MaxMood ? m : null;

    /// <summary>
    /// The entry under a heading. A month or year heading with nothing under it
    /// (one that just groups the days below it) is no entry: null.
    /// </summary>
    public static ImportedEntry? Section(HeadingDate when, List<string> lines, bool plain = false)
    {
        var m = SectionMeta(lines, plain);
        if (!when.Period.IsDay && m.Content.Length == 0 && m.Tags.Count == 0 && m.Journals.Count == 0 && m.Summary is null && when.Title is null && !m.Starred && !m.Blurred) return null;
        return new ImportedEntry(when.Period.Start, m.Content, m.Tags, m.Summary, when.Period.Precision, when.Period.IsDay ? null : when.Title, when.Note,
            m.Starred, when.Period.IsDay ? m.Mood : null, JournalNames(m.Journals), when.Period.RangeEnd, Blurred: m.Blurred);
    }

    private record struct Meta(List<string> Tags, string? Summary, bool Starred, int? Mood, string Content, List<string> Journals, bool Blurred = false);

    /// <summary>Reads the labeled "Tags:" / "Summary:" / "Starred:" / "Mood:" lines at the top of a day, returning the rest as Markdown.</summary>
    private static Meta SectionMeta(List<string> lines, bool plain = false)
    {
        var tags = new List<string>();
        var journals = new List<string>();
        string? summary = null;
        var starred = false;
        var blurred = false;
        int? mood = null;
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
            var jl = JournalsLine().Match(line);
            if (jl.Success && journals.Count == 0)
            {
                journals.AddRange(Unescape(jl.Groups[1].Value).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length > 0));
                i++;
                continue;
            }
            if (!starred && StarredLine().IsMatch(line)) { starred = true; i++; continue; }
            if (!blurred && BlurredLine().IsMatch(line)) { blurred = true; i++; continue; }
            var md = MoodLine().Match(line);
            if (md.Success && mood is null) { mood = int.Parse(md.Groups[1].Value, CultureInfo.InvariantCulture); i++; continue; }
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
        return new Meta(tags, summary, starred, mood, content, journals, blurred);
    }

    private static string Unescape(string s) => EscapedChar().Replace(s, "$1").Replace("&amp;", "&").Replace("&lt;", "<");
    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!~<>|])")] private static partial Regex EscapedChar();

    private static (HeadingDate? date, string? title, List<string> tags, string? summary, bool starred, int? mood, List<string> journals, string body) FrontMatter(string text)
    {
        if (!text.StartsWith("---\n")) return (null, null, [], null, false, null, [], text);
        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) return (null, null, [], null, false, null, [], text);
        var yaml = text[4..end];
        var bodyStart = text.IndexOf('\n', end + 4);
        var body = bodyStart < 0 ? "" : text[(bodyStart + 1)..];
        HeadingDate? date = null;
        string? title = null;
        var tags = new List<string>();
        var journals = new List<string>();
        string? summary = null;
        var starred = false;
        int? mood = null;
        string? listKey = null;
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (listKey == "tags" && line.TrimStart().StartsWith("- ")) { tags.Add(YamlScalar(line.TrimStart()[2..])); continue; }
            if (listKey == "journals" && line.TrimStart().StartsWith("- ")) { journals.Add(YamlScalar(line.TrimStart()[2..])); continue; }
            listKey = null;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "date" or "created" or "day":
                    var v = YamlScalar(value);
                    date ??= (Period.TryParse(v, out var fp) ? new HeadingDate(fp, null, null) : null)
                        ?? (ParseDateHeading(v.Split('T', ' ')[0]) is { } fd ? new HeadingDate(Period.Day(fd), null, null) : null)
                        ?? ParseHeading(v, markdown: false);
                    break;
                case "title":
                    var t = EntryService.NormalizeTitle(YamlScalar(value));
                    title = t.Length > 0 ? t : null;
                    break;
                case "tags" or "keywords":
                    if (value.Length == 0) listKey = "tags";
                    else tags.AddRange(value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(YamlScalar));
                    break;
                case "journals" or "journal":
                    if (value.Length == 0) listKey = "journals";
                    else journals.AddRange(value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(YamlScalar));
                    break;
                case "summary":
                    summary = YamlScalar(value);
                    break;
                case "starred" or "favorite" or "favourite":
                    starred = YamlScalar(value).ToLowerInvariant() is "true" or "yes";
                    break;
                case "mood" or "rating":
                    mood = int.TryParse(YamlScalar(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mv) ? ValidMood(mv) : null;
                    break;
            }
        }
        return (date, title, tags.Where(t => t.Length > 0).ToList(), string.IsNullOrWhiteSpace(summary) ? null : summary, starred, mood, journals, body);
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

    /// <summary>
    /// Sorts entries by date (each period's day entries first, then ranges, months and years starting
    /// on it), keeping file order otherwise. Entries for the same date stay separate: a day can have several.
    /// </summary>
    public static List<ImportedEntry> Merge(List<ImportedEntry> entries)
    {
        if (entries.Count > MaxEntries) throw new ImportFormatException($"That import has more than {MaxEntries:N0} entries.");
        return entries.OrderBy(e => e.Date).ThenBy(e => Period.Rank(e.Precision)).ToList();   // stable: file order otherwise
    }

    // ── Headings with part of a date, or a range ─────────────────────────────
    private const string MonthNames = "january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|sept|oct|nov|dec";
    [GeneratedRegex(@"^(?:(?<mon>" + MonthNames + @")\.?,?\s+(?<y>\d{4})|(?<iy>\d{4})-(?<im>\d{2})|(?<season>spring|summer|fall|autumn|winter),?\s+(?<sy>\d{4})|(?<yo>\d{4}))(?:\s*(?:—|–|:|\s-\s)\s*(?<t>.*?))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PeriodHeadingRx();

    /// <summary>
    /// When a heading says: a whole date (a day), only a month or a year (with
    /// an optional title after a dash or colon: "June 2019 — Moving house"),
    /// a season ("Summer 2019", dated to the year), or a range of dates
    /// ("June 1–5, 2019", "2018–2019", with an optional title after a dash or
    /// colon). Anything that isn't one of those isn't a date heading: null.
    /// </summary>
    public static HeadingDate? ParseHeading(string raw, bool markdown = true)
    {
        var plain = markdown ? StripInlineMarks(raw) : raw.Trim();
        if (ParseDateHeading(plain) is { } d) return new HeadingDate(Period.Day(d), null, null);
        // A range first ("2018–2019" isn't the year 2018 titled "2019"), then a range with a title after it.
        if (ParseRange(plain) is { } r) return r;
        var src = raw.Trim();
        if (markdown && src.Length > 4 && ((src.StartsWith("**") && src.EndsWith("**")) || (src.StartsWith("__") && src.EndsWith("__")))) src = src[2..^2].Trim();
        if (src.Length <= 260)
            for (var i = src.Length - 2; i > 0; i--)
                foreach (var sep in new[] { " — ", " – ", " - ", ": " })
                    if (string.CompareOrdinal(src, i, sep, 0, sep.Length) == 0 && ParseRange(markdown ? StripInlineMarks(src[..i]) : src[..i]) is { } titled)
                    {
                        var rest = src[(i + sep.Length)..];
                        var t = EntryService.NormalizeTitle(markdown ? Unescape(rest).Replace("**", "").Replace("__", "") : rest);
                        return titled with { Title = t.Length > 0 ? t : null };
                    }
        return ParsePeriodHeading(raw, markdown);
    }

    private static HeadingDate? ParsePeriodHeading(string raw, bool markdown)
    {
        var s = raw.Trim();
        if (s.Length > 260) return null;
        if (markdown && s.Length > 4 && ((s.StartsWith("**") && s.EndsWith("**")) || (s.StartsWith("__") && s.EndsWith("__")))) s = s[2..^2].Trim();
        var m = PeriodHeadingRx().Match(s);
        if (!m.Success) return null;
        var t = m.Groups["t"].Success ? (markdown ? Unescape(m.Groups["t"].Value) : m.Groups["t"].Value) : "";
        if (markdown) t = t.Replace("**", "").Replace("__", "");
        t = EntryService.NormalizeTitle(t);
        string? title = t.Length > 0 ? t : null;
        Period p;
        string note;
        static bool Year(string v, out int y) => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out y) && y is >= 1800 and <= 2299;
        if (m.Groups["mon"].Success || m.Groups["iy"].Success)
        {
            var month = m.Groups["mon"].Success ? MonthNumber(m.Groups["mon"].Value) : int.Parse(m.Groups["im"].Value, CultureInfo.InvariantCulture);
            if (!Year(m.Groups["mon"].Success ? m.Groups["y"].Value : m.Groups["iy"].Value, out var y) || month is < 1 or > 12) return null;
            p = Period.Month(y, month);
            note = "Only a month and year were given.";
        }
        else if (m.Groups["season"].Success)
        {
            if (!Year(m.Groups["sy"].Value, out var y)) return null;
            p = Period.Year(y);
            var season = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(m.Groups["season"].Value.ToLowerInvariant());
            title = EntryService.NormalizeTitle($"{season} {y}" + (title is null ? "" : $" — {title}"));
            note = $"Only a season was given, so it's dated to {y}.";
        }
        else
        {
            if (!Year(m.Groups["yo"].Value, out var y)) return null;
            p = Period.Year(y);
            note = "Only a year was given.";
        }
        return new HeadingDate(p, title, note);
    }

    private static int MonthNumber(string name) =>
        Array.FindIndex(["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"], n => name.ToLowerInvariant().StartsWith(n)) + 1;

    [GeneratedRegex(@"\s*(?:–|—|\bto\b|\bthrough\b|\bthru\b|\buntil\b|\btill\b)\s*", RegexOptions.IgnoreCase)] private static partial Regex RangeWord();
    [GeneratedRegex(@"^(\d{4})-(\d{1,2})(?:-(\d{1,2}))?$")] private static partial Regex IsoPart();
    [GeneratedRegex(@"^(\d{1,2})/(\d{1,2})(?:/(\d{4}))?$")] private static partial Regex UsPart();

    /// <summary>A range entry from "June 1–5, 2019", "June 1 to July 3, 2019", "2019-06-01 – 2019-06-05", "June–July 2019" or "2018–2019".</summary>
    private static HeadingDate? ParseRange(string text)
    {
        var s = text.Trim();
        if (s.Length is 0 or > 80) return null;
        var n = Weekday().Replace(s, " ");
        n = Ordinal().Replace(n, "$1");
        n = RangeWord().Replace(n, " - ");
        n = Regex.Replace(n, @"[,()\[\]·•|]", " ");
        n = Regex.Replace(n, @"\s+", " ").Trim();
        for (var i = n.IndexOf('-'); i > 0; i = n.IndexOf('-', i + 1))
        {
            var left = Part(n[..i].Trim());
            var right = Part(n[(i + 1)..].Trim());
            if (left is null || right is null) continue;
            var (ly, lm, ld) = left.Value;
            var (ry, rm, rd) = right.Value;
            ly ??= ry; ry ??= ly;
            if (rd is not null && rm is null) rm = lm;           // "June 1-5"
            if (ld is not null && lm is null) lm = rm;           // "1-5 June"
            if (ld is not null && lm is null) continue;
            if (ly is null || ry is null || (ld is null) != (rd is null) || (lm is null) != (rm is null)) continue;
            if (ld is null && lm is null && rm is null && n[..i].Trim().Length != 4) continue;
            DateOnly start, end;
            try
            {
                start = new DateOnly(ly.Value, lm ?? 1, ld ?? 1);
                end = new DateOnly(ry.Value, rm ?? 12, rd ?? (rm is null ? 31 : DateTime.DaysInMonth(ry.Value, rm.Value)));
            }
            catch (ArgumentOutOfRangeException) { continue; }
            if (end <= start || start < EntryService.MinDate || end > EntryService.MaxDate) continue;
            return new HeadingDate(Period.Range(start, end), null, null);
        }
        return null;
    }

    /// <summary>Year, month and day named by one side of a range ("June 1", "5 2019", "2019-06-01", "July", "2019").</summary>
    private static (int? y, int? m, int? d)? Part(string s)
    {
        if (s.Length == 0) return null;
        if (IsoPart().Match(s) is { Success: true } iso)
            return (int.Parse(iso.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(iso.Groups[2].Value, CultureInfo.InvariantCulture),
                iso.Groups[3].Success ? int.Parse(iso.Groups[3].Value, CultureInfo.InvariantCulture) : null);
        if (UsPart().Match(s) is { Success: true } us)
            return (us.Groups[3].Success ? int.Parse(us.Groups[3].Value, CultureInfo.InvariantCulture) : null,
                int.Parse(us.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(us.Groups[2].Value, CultureInfo.InvariantCulture));
        int? y = null, m = null, d = null;
        foreach (var tok in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = tok.TrimEnd('.');
            if (Regex.IsMatch(t, "^(" + MonthNames + ")$", RegexOptions.IgnoreCase)) { if (m is not null) return null; m = MonthNumber(t); }
            else if (t.Length == 4 && int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var yy) && yy is >= 1800 and <= 2299) { if (y is not null) return null; y = yy; }
            else if (t.Length <= 2 && int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var dd) && dd is >= 1 and <= 31) { if (d is not null) return null; d = dd; }
            else return null;
        }
        return (y, m, d);
    }
}

public class ImportFormatException(string message) : Exception(message);
