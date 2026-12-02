using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Journal.Services.Formats;

public record ExportEntry(DateOnly Date, string Markdown, IReadOnlyList<string> Tags, string? Summary, DateTime CreatedAt, DateTime UpdatedAt);

public record ExportOptions(bool IncludeTags = true, bool IncludeSummaries = false);

/// <summary>
/// Writes a journal (oldest first) as Markdown, plain text, Word, a zip of
/// one Markdown file per day, or JSON. Every format can be imported back:
/// days are headed by their date, and tags/summaries use the labelled lines
/// <see cref="JournalImport"/> recognises.
/// </summary>
public static class JournalExport
{
    public static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    public static string LongDate(DateOnly d) => d.ToString("dddd, MMMM d, yyyy", En);

    private static List<string> MetaLines(ExportEntry e, ExportOptions o)
    {
        var lines = new List<string>();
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
            sb.Append("\n# ").Append(LongDate(e.Date)).Append("\n\n");
            foreach (var m in MetaLines(e, o)) sb.Append('*').Append(MarkdownText.EscapeInline(m)).Append("*\n\n");
            sb.Append(e.Markdown.Trim()).Append('\n');
        }
        return sb.ToString();
    }

    public static string PlainText(IReadOnlyList<ExportEntry> entries, ExportOptions o)
    {
        var sb = new StringBuilder();
        sb.Append("JOURNAL\n").Append(Subtitle(entries)).Append('\n');
        foreach (var e in entries)
        {
            var heading = LongDate(e.Date);
            sb.Append("\n\n").Append(heading).Append('\n').Append(new string('=', heading.Length)).Append("\n\n");
            foreach (var m in MetaLines(e, o)) sb.Append(m).Append("\n\n");
            sb.Append(MarkdownText.ToPlainText(e.Markdown)).Append('\n');
        }
        return sb.ToString();
    }

    public static byte[] Docx(IReadOnlyList<ExportEntry> entries, ExportOptions o) =>
        DocxWriter.Write("Journal", Subtitle(entries),
            entries.Select(e => new DocxSection(LongDate(e.Date), MetaLines(e, o), e.Markdown)));

    /// <summary>One Markdown file per day (yyyy/yyyy-MM-dd.md) with YAML front matter — works with Obsidian and similar apps.</summary>
    public static byte[] Zip(IReadOnlyList<ExportEntry> entries, ExportOptions o)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var e in entries)
            {
                var file = zip.CreateEntry($"{e.Date:yyyy}/{e.Date:yyyy-MM-dd}.md", CompressionLevel.Optimal);
                using var w = new StreamWriter(file.Open(), new UTF8Encoding(false));
                w.Write("---\n");
                w.Write($"date: {e.Date:yyyy-MM-dd}\n");
                if (o.IncludeTags && e.Tags.Count > 0) w.Write("tags: [" + string.Join(", ", e.Tags.Select(YamlString)) + "]\n");
                if (o.IncludeSummaries && !string.IsNullOrWhiteSpace(e.Summary)) w.Write("summary: " + YamlString(e.Summary.Trim().Replace("\n", " ")) + "\n");
                w.Write("---\n\n");
                w.Write(e.Markdown.Trim());
                w.Write('\n');
            }
        }
        return ms.ToArray();
    }

    private static string YamlString(string s) => JsonSerializer.Serialize(s);   // JSON strings are valid YAML

    public static byte[] Json(IReadOnlyList<ExportEntry> entries, ExportOptions o) =>
        JsonSerializer.SerializeToUtf8Bytes(new JsonExport(
            JsonExport.FormatName, 1, DateTime.UtcNow,
            entries.Select(e => new JsonExportEntry(
                e.Date.ToString("yyyy-MM-dd"), e.Markdown,
                o.IncludeTags ? e.Tags.ToList() : [],
                o.IncludeSummaries ? e.Summary : null,
                e.CreatedAt, e.UpdatedAt)).ToList()),
            new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}

public record JsonExport(string Format, int Version, DateTime ExportedAt, List<JsonExportEntry> Entries)
{
    public const string FormatName = "journal-export";
}
public record JsonExportEntry(string Date, string Content, List<string>? Tags, string? Summary, DateTime? CreatedAt, DateTime? UpdatedAt);
