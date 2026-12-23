using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Journal.Models;

namespace Journal.Services.Formats;

public record ExportEntry(DateOnly Date, string Markdown, IReadOnlyList<string> Tags, string? Summary, DateTime CreatedAt, DateTime UpdatedAt,
    DatePrecision Precision = DatePrecision.Day, string? Title = null, bool Starred = false, int? Mood = null, IReadOnlyList<JournalRef>? Journals = null,
    DateOnly? End = null, IReadOnlyList<ExportPhoto>? Photos = null, bool Blurred = false, IReadOnlyList<ExportVoiceNote>? VoiceNotes = null)
{
    public Period Period => new(Date, Precision, Precision == DatePrecision.Range ? End : null);
}

public record ExportOptions(bool IncludeTags = true, bool IncludeSummaries = false);

/// <summary>
/// Writes a journal (oldest first) as Markdown, plain text, Word, a zip of
/// one Markdown file per entry, or JSON. Every format can be imported back:
/// entries are headed by their date (a day with several entries has several headings),
/// and tags, summaries, stars and ratings use the labeled lines
/// <see cref="JournalImport"/> recognizes.
/// </summary>
public static class JournalExport
{
    public static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    public static string LongDate(DateOnly d) => d.ToString("dddd, MMMM d, yyyy", En);

    /// <summary>An entry's heading: its date, or its range, month or year and title ("June 1–5, 2019 — Trip", "June 2019 — Moving house"), which the importer reads back.</summary>
    public static string Heading(ExportEntry e, bool markdown)
    {
        if (e.Precision == DatePrecision.Day) return LongDate(e.Date);
        var label = e.Period.Label;
        return string.IsNullOrWhiteSpace(e.Title) ? label : label + " — " + (markdown ? MarkdownText.EscapeInline(e.Title.Trim()) : e.Title.Trim());
    }
    private static List<string> MetaLines(ExportEntry e, ExportOptions o)
    {
        var lines = new List<string>();
        if (e.Starred) lines.Add("Starred: yes");
        if (e.Blurred) lines.Add("Blurred: yes");
        if (e.Mood is { } m) lines.Add($"Mood: {m}/5");
        if (e.Journals is { Count: > 0 } js) lines.Add("Journals: " + string.Join(", ", js.Select(j => j.Name)));
        if (o.IncludeTags && e.Tags.Count > 0) lines.Add("Tags: " + string.Join(", ", e.Tags));
        if (o.IncludeSummaries && !string.IsNullOrWhiteSpace(e.Summary)) lines.Add("Summary: " + e.Summary.Trim().Replace("\n", " "));
        return lines;
    }

    private static string Subtitle(IReadOnlyList<ExportEntry> entries) =>
        $"Exported {DateTime.Now.ToString("MMMM d, yyyy", En)} · {entries.Count} {(entries.Count == 1 ? "entry" : "entries")}";

    public static string Markdown(IReadOnlyList<ExportEntry> entries, ExportOptions o)
    {
        var sb = new StringBuilder();
        sb.Append("# Journal\n\n*").Append(Subtitle(entries)).Append("*\n");
        foreach (var e in entries)
        {
            sb.Append("\n# ").Append(Heading(e, markdown: true)).Append("\n\n");
            foreach (var m in MetaLines(e, o)) sb.Append('*').Append(MarkdownText.EscapeInline(m)).Append("*\n\n");
            sb.Append(e.Markdown.Trim()).Append('\n');
            // Photos go in the file itself, each on a line of its own, so it imports back with them.
            foreach (var p in e.Photos ?? []) sb.Append('\n').Append(PhotoLines.Line(p.DataUrl)).Append('\n');
            foreach (var v in e.VoiceNotes ?? []) sb.Append('\n').Append(VoiceLines.Line(v.DataUrl, v.Seconds)).Append('\n');
        }
        return sb.ToString();
    }

    public static string PlainText(IReadOnlyList<ExportEntry> entries, ExportOptions o)
    {
        var sb = new StringBuilder();
        sb.Append("JOURNAL\n").Append(Subtitle(entries)).Append('\n');
        foreach (var e in entries)
        {
            var heading = Heading(e, markdown: false);
            sb.Append("\n\n").Append(heading).Append('\n').Append(new string('=', heading.Length)).Append("\n\n");
            foreach (var m in MetaLines(e, o)) sb.Append(m).Append("\n\n");
            sb.Append(MarkdownText.ToPlainText(e.Markdown)).Append('\n');
            // Plain text can't hold pictures: say so (the importer skips this line).
            if (e.Photos is { Count: > 0 } ps)
                sb.Append('\n').Append($"Photos: {ps.Count} (not in plain-text exports; export as zip, Word or JSON to keep them)").Append('\n');
            if (e.VoiceNotes is { Count: > 0 } vs) sb.Append('\n').Append(VoiceLines.Note(vs.Count)).Append('\n');
        }
        return sb.ToString();
    }

    public static byte[] Docx(IReadOnlyList<ExportEntry> entries, ExportOptions o) =>
        DocxWriter.Write("Journal", Subtitle(entries),
            entries.Select(e => new DocxSection(Heading(e, markdown: false), MetaLines(e, o),
                e.VoiceNotes is { Count: > 0 } vs ? e.Markdown.TrimEnd() + "\n\n" + VoiceLines.Note(vs.Count) + "\n" : e.Markdown, e.Photos)));

    /// <summary>
    /// One Markdown file per entry with YAML front matter — works with Obsidian
    /// and similar apps. Days are yyyy/yyyy-MM-dd.md (yyyy-MM-dd (2).md for a day's
    /// second entry); range, month and year entries are yyyy/yyyy-MM-dd to yyyy-MM-dd Title.md,
    /// yyyy/yyyy-MM Title.md or yyyy/yyyy Title.md. The date itself is in the front matter.
    /// </summary>
    public static byte[] Zip(IReadOnlyList<ExportEntry> entries, ExportOptions o)
    {
        using var ms = new MemoryStream();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var e in entries)
            {
                var stem = $"{e.Date:yyyy}/{e.Period.Key.Replace("/", " to ")}";
                if (!e.Period.IsDay)
                {
                    var title = FileSafe(e.Title);
                    stem += " " + (title.Length > 0 ? title : "entry");
                }
                var name = stem;
                for (var n = 2; used.Contains(name + ".md"); n++) name = $"{stem} ({n})";
                used.Add(name + ".md");
                var file = zip.CreateEntry(name + ".md", CompressionLevel.Optimal);
                // Photos: files in a photos folder beside the entry, linked from it (so other apps show them too).
                var photos = (e.Photos ?? []).Select((p, i) => (p, file: $"{Path.GetFileName(name)}-{i + 1}{p.Extension}")).ToList();
                var voices = (e.VoiceNotes ?? []).Select((v, i) => (v, file: $"{Path.GetFileName(name)}-{i + 1}{v.Extension}")).ToList();
                using (var w = new StreamWriter(file.Open(), new UTF8Encoding(false)))
                {
                    w.Write("---\n");
                    w.Write($"date: {e.Period.Key}\n");
                    if (!e.Period.IsDay && !string.IsNullOrWhiteSpace(e.Title)) w.Write("title: " + YamlString(e.Title.Trim()) + "\n");
                    if (e.Starred) w.Write("starred: true\n");
                    if (e.Blurred) w.Write("blurred: true\n");
                    if (e.Mood is { } mood) w.Write($"mood: {mood}\n");
                    if (e.Journals is { Count: > 0 } js) w.Write("journals: [" + string.Join(", ", js.Select(j => YamlString(j.Name))) + "]\n");
                    if (o.IncludeTags && e.Tags.Count > 0) w.Write("tags: [" + string.Join(", ", e.Tags.Select(YamlString)) + "]\n");
                    if (o.IncludeSummaries && !string.IsNullOrWhiteSpace(e.Summary)) w.Write("summary: " + YamlString(e.Summary.Trim().Replace("\n", " ")) + "\n");
                    w.Write("---\n\n");
                    w.Write(e.Markdown.Trim());
                    w.Write('\n');
                    foreach (var (_, f) in photos) w.Write("\n" + PhotoLines.Line("photos/" + f) + "\n");
                    foreach (var (v, f) in voices) w.Write("\n" + VoiceLines.Line("voice/" + f, v.Seconds) + "\n");
                }
                foreach (var (v, f) in voices)
                {
                    using var vs = zip.CreateEntry($"{e.Date:yyyy}/voice/{f}", CompressionLevel.NoCompression).Open();
                    vs.Write(v.Bytes);
                }
                foreach (var (p, f) in photos)
                {
                    // Pictures are already compressed.
                    using var ps = zip.CreateEntry($"{e.Date:yyyy}/photos/{f}", CompressionLevel.NoCompression).Open();
                    ps.Write(p.Bytes);
                }
            }
        }
        return ms.ToArray();
    }

    private static string YamlString(string s) => JsonSerializer.Serialize(s);   // JSON strings are valid YAML

    /// <summary>A title made safe for a file name (no path or reserved characters, at most 60 characters).</summary>
    private static string FileSafe(string? title)
    {
        var t = Regex.Replace(title ?? "", @"[\\/:*?""<>|\x00-\x1f]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim().Trim('.');
        return t.Length <= 60 ? t : t[..60].TrimEnd();
    }

    public static byte[] Json(IReadOnlyList<ExportEntry> entries, ExportOptions o, IReadOnlyList<JsonTemplate>? templates = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new JsonExport(
            JsonExport.FormatName, 1, DateTime.UtcNow,
            entries.Select(e => new JsonExportEntry(
                e.Period.Key, e.Markdown,
                o.IncludeTags ? e.Tags.ToList() : [],
                o.IncludeSummaries ? e.Summary : null,
                e.CreatedAt, e.UpdatedAt,
                e.Period.IsDay || string.IsNullOrWhiteSpace(e.Title) ? null : e.Title.Trim(),
                e.Starred ? true : null, e.Mood, e.Journals is { Count: > 0 } js ? js.ToList() : null,
                Photos: e.Photos is { Count: > 0 } ps ? ps.Select(p => new JsonPhoto(p.DataUrl)).ToList() : null,
                Blurred: e.Blurred ? true : null,
                VoiceNotes: e.VoiceNotes is { Count: > 0 } vs ? vs.Select(v => new JsonVoiceNote(v.DataUrl, v.Seconds > 0 ? v.Seconds : null)).ToList() : null)).ToList(),
            templates is { Count: > 0 } ts ? ts.ToList() : null),
            new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
}

/// <summary>The JSON export. <c>Templates</c>: the person's writing templates (only this format keeps them).</summary>
public record JsonExport(string Format, int Version, DateTime ExportedAt, List<JsonExportEntry> Entries, List<JsonTemplate>? Templates = null)
{
    public const string FormatName = "journal-export";
}
/// <summary>One entry in the JSON export. <c>Date</c> is "2026-06-01" for a day, or "2026-06-01/2026-06-05", "2026-06" or "2026" for a range, month or year entry (which can have a title).
/// <c>Ref</c> is only sent by the import review screen, to match what the import does to its rows (never exported).</summary>
public record JsonExportEntry(string Date, string Content, List<string>? Tags, string? Summary, DateTime? CreatedAt, DateTime? UpdatedAt, string? Title = null,
    bool? Starred = null, int? Mood = null, List<JournalRef>? Journals = null, string? Ref = null, List<JsonPhoto>? Photos = null, bool? Blurred = null,
    List<JsonVoiceNote>? VoiceNotes = null);

public record JsonTemplate(string Name, string Content);

/// <summary>A photo in the JSON export: the picture as a data URL ("data:image/jpeg;base64,…"). The import review screen also sends a preview.</summary>
public record JsonPhoto(string Image, string? Thumb = null);

/// <summary>A voice note in the JSON export: the recording as a data URL ("data:audio/webm;base64,…") and its length in seconds.</summary>
public record JsonVoiceNote(string Audio, int? Seconds = null);

/// <summary>A journal an entry is in: its name, and (in JSON) its color.</summary>
public record JournalRef(string Name, string? Color = null);
