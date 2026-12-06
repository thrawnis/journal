using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Journal.Services.Formats;

/// <summary>
/// Reads a Word document as Markdown: headings (by style, in any language,
/// or outline level), bold/italic/underline/strike, links, line breaks,
/// bulleted and numbered lists (nested), quotes and tables.
/// </summary>
public static class DocxReader
{
    public static string ToMarkdown(Stream docx)
    {
        using var doc = WordprocessingDocument.Open(docx, false);
        var main = doc.MainDocumentPart ?? throw new InvalidDataException("This Word file has no document body.");
        var body = main.Document?.Body ?? throw new InvalidDataException("This Word file has no document body.");
        var ctx = new Ctx(main);
        var sb = new StringBuilder();
        string? lastKind = null;
        foreach (var el in body.ChildElements)
        {
            switch (el)
            {
                case Paragraph p:
                    var (kind, line) = ReadParagraph(p, ctx);
                    if (line is not null)
                    {
                        // Consecutive list items stay one list; everything else is its own block.
                        if (lastKind is not null && !(kind == "list" && lastKind == "list")) sb.Append('\n');
                        sb.Append(line).Append('\n');
                        lastKind = kind;
                    }
                    else lastKind = null;
                    // Pictures in the paragraph: each on a line of its own, read as the entry's photos.
                    foreach (var url in Pictures(p, ctx))
                    {
                        if (lastKind is not null) sb.Append('\n');
                        sb.Append(PhotoLines.Line(url)).Append('\n');
                        lastKind = "photo";
                    }
                    break;
                case Table t:
                    if (lastKind is not null) sb.Append('\n');
                    sb.Append(ReadTable(t, ctx));
                    lastKind = "table";
                    break;
                case SdtBlock sdt:
                    foreach (var inner in sdt.Descendants<Paragraph>())
                    {
                        var (k, l) = ReadParagraph(inner, ctx);
                        if (l is null) continue;
                        if (lastKind is not null) sb.Append('\n');
                        sb.Append(l).Append('\n');
                        lastKind = k;
                    }
                    break;
            }
        }
        return sb.ToString().Trim() + "\n";
    }

    /// <summary>The pictures in a paragraph (JPEG or PNG; others are skipped), as data URLs.</summary>
    private static IEnumerable<string> Pictures(OpenXmlElement p, Ctx ctx)
    {
        foreach (var blip in p.Descendants<DocumentFormat.OpenXml.Drawing.Blip>())
        {
            if (blip.Embed?.Value is not { } id) continue;
            OpenXmlPart? part;
            try { part = ctx.Main.GetPartById(id); } catch (ArgumentOutOfRangeException) { continue; }
            if (part is not ImagePart image) continue;
            using var s = image.GetStream();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var bytes = ms.ToArray();
            if (PhotoService.Sniff(bytes) is { } type) yield return $"data:{type};base64,{Convert.ToBase64String(bytes)}";
        }
    }

    private sealed class Ctx(MainDocumentPart main)
    {
        public MainDocumentPart Main { get; } = main;
        private readonly Dictionary<string, Style> _styles = main.StyleDefinitionsPart?.Styles?.Elements<Style>()
            .Where(s => s.StyleId?.Value is not null).GroupBy(s => s.StyleId!.Value!).ToDictionary(g => g.Key, g => g.First()) ?? [];
        public Dictionary<int, int> Counters { get; } = [];

        public Style? StyleOf(string? id) => id is not null && _styles.TryGetValue(id, out var s) ? s : null;

        /// <summary>Heading level from the style (following based-on), or 0.</summary>
        public int HeadingLevel(string? styleId, ParagraphProperties? ppr)
        {
            if (ppr?.OutlineLevel?.Val?.Value is int o && o < 6) return o + 1;
            for (var guard = 0; styleId is not null && guard < 10; guard++)
            {
                var s = StyleOf(styleId);
                var name = (s?.StyleName?.Val?.Value ?? styleId).ToLowerInvariant().Replace(" ", "");
                if (name == "title") return 1;
                if (name.StartsWith("heading") && int.TryParse(name["heading".Length..], out var n) && n is >= 1 and <= 6) return n;
                if (s?.StyleParagraphProperties?.OutlineLevel?.Val?.Value is int so && so < 6) return so + 1;
                styleId = s?.BasedOn?.Val?.Value;
            }
            return 0;
        }

        public bool IsQuote(string? styleId)
        {
            var name = (StyleOf(styleId)?.StyleName?.Val?.Value ?? styleId ?? "").ToLowerInvariant();
            return name.Contains("quote");
        }

        public bool IsCode(string? styleId)
        {
            var name = (StyleOf(styleId)?.StyleName?.Val?.Value ?? styleId ?? "").ToLowerInvariant();
            return name is "code" or "html preformatted" or "plain text";
        }

        /// <summary>Is numbering instance numId at level ilvl a numbered (not bulleted) list?</summary>
        public bool IsOrdered(int numId, int ilvl)
        {
            var numbering = Main.NumberingDefinitionsPart?.Numbering;
            var inst = numbering?.Elements<NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == numId);
            var absId = inst?.AbstractNumId?.Val?.Value;
            var abs = numbering?.Elements<AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == absId);
            var level = abs?.Elements<Level>().FirstOrDefault(l => l.LevelIndex?.Value == ilvl);
            var fmt = level?.NumberingFormat?.Val?.Value;
            return fmt is not null && fmt != NumberFormatValues.Bullet && fmt != NumberFormatValues.None;
        }
    }

    private static (string kind, string? line) ReadParagraph(Paragraph p, Ctx ctx)
    {
        var ppr = p.ParagraphProperties;
        var styleId = ppr?.ParagraphStyleId?.Val?.Value;
        var text = Runs(p, ctx);
        if (ctx.IsCode(styleId))
        {
            var raw = string.Concat(p.Descendants<Text>().Select(t => t.Text));
            return raw.Length == 0 ? ("code", null) : ("code", "    " + raw);
        }
        if (string.IsNullOrWhiteSpace(text)) return ("blank", null);

        var heading = ctx.HeadingLevel(styleId, ppr);
        if (heading > 0) return ("heading", new string('#', heading) + " " + text.Replace("\\\n", " ").Trim());

        var num = ppr?.NumberingProperties;
        if (num?.NumberingId?.Val?.Value is int numId && numId > 0)
        {
            var ilvl = num.NumberingLevelReference?.Val?.Value ?? 0;
            var ordered = ctx.IsOrdered(numId, ilvl);
            var indent = new string(' ', ilvl * 3);
            var marker = "- ";
            if (ordered)
            {
                var key = numId * 16 + ilvl;
                ctx.Counters[key] = ctx.Counters.GetValueOrDefault(key) + 1;
                // A shallower item restarts deeper counters.
                foreach (var k in ctx.Counters.Keys.Where(k => k / 16 == numId && k % 16 > ilvl).ToList()) ctx.Counters.Remove(k);
                marker = ctx.Counters[key] + ". ";
            }
            return ("list", indent + marker + text.Replace("\\\n", "\\\n" + indent + new string(' ', marker.Length)));
        }
        if (ctx.IsQuote(styleId)) return ("quote", "> " + text.Replace("\\\n", "\\\n> "));
        return ("para", MarkdownTextLeading(text));
    }

    // A paragraph that happens to start with "#", "1." etc. must stay a paragraph.
    private static string MarkdownTextLeading(string text) =>
        text.Length > 0 && (text[0] is '#' or '>' or '-' or '+' || (char.IsDigit(text[0]) && System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d+[.)]\s")))
            ? (char.IsDigit(text[0]) ? System.Text.RegularExpressions.Regex.Replace(text, @"^(\d+)([.)])", "$1\\$2") : "\\" + text)
            : text;

    private record struct Fmt(bool Bold, bool Italic, bool Underline, bool Strike, string? Link);

    private static string Runs(OpenXmlElement container, Ctx ctx)
    {
        var segments = new List<(string text, Fmt fmt)>();
        Collect(container, ctx, null, segments);
        // Merge neighbors with the same formatting so "**a****b**" becomes "**ab**".
        var merged = new List<(string text, Fmt fmt)>();
        foreach (var s in segments)
        {
            if (merged.Count > 0 && merged[^1].fmt == s.fmt && s.text != "\n" && merged[^1].text != "\n")
                merged[^1] = (merged[^1].text + s.text, s.fmt);
            else merged.Add(s);
        }
        var sb = new StringBuilder();
        foreach (var (text, fmt) in merged)
        {
            if (text == "\n") { sb.Append("\\\n"); continue; }
            var core = text.Trim();
            if (core.Length == 0) { sb.Append(text); continue; }
            var lead = text[..(text.Length - text.TrimStart().Length)];
            var trail = text[text.TrimEnd().Length..];
            var md = MarkdownText.EscapeInline(core);
            if (fmt.Strike) md = $"~~{md}~~";
            if (fmt.Underline && fmt.Link is null) md = $"<u>{md}</u>";
            if (fmt.Italic) md = $"*{md}*";
            if (fmt.Bold) md = $"**{md}**";
            if (fmt.Link is not null) md = $"[{md}](<{fmt.Link.Replace(">", "%3E")}>)";
            sb.Append(lead).Append(md).Append(trail);
        }
        var result = sb.ToString();
        while (result.EndsWith("\\\n")) result = result[..^2];
        return result.Trim();
    }

    private static void Collect(OpenXmlElement el, Ctx ctx, string? link, List<(string, Fmt)> output)
    {
        foreach (var child in el.ChildElements)
        {
            switch (child)
            {
                case Run r:
                    var rp = r.RunProperties;
                    var fmt = new Fmt(
                        On(rp?.Bold), On(rp?.Italic),
                        rp?.Underline?.Val is { } u && u.Value != UnderlineValues.None,
                        On(rp?.Strike) || On(rp?.DoubleStrike),
                        link);
                    foreach (var part in r.ChildElements)
                    {
                        if (part is Text t) output.Add((t.Text, fmt));
                        else if (part is TabChar) output.Add((" ", fmt));
                        else if (part is Break or CarriageReturn) output.Add(("\n", fmt));
                    }
                    break;
                case Hyperlink h:
                    string? url = null;
                    if (h.Id?.Value is string id)
                        url = ctx.Main.HyperlinkRelationships.FirstOrDefault(x => x.Id == id)?.Uri.OriginalString;
                    Collect(h, ctx, url ?? link, output);
                    break;
                case ParagraphProperties:
                    break;
                default:
                    if (child.HasChildren) Collect(child, ctx, link, output);
                    break;
            }
        }
    }

    private static bool On(OnOffType? t) => t is not null && (t.Val is null || t.Val.Value);

    private static string ReadTable(Table t, Ctx ctx)
    {
        var rows = t.Elements<TableRow>()
            .Select(r => r.Elements<TableCell>()
                .Select(c => string.Join(" ", c.Elements<Paragraph>().Select(p => Runs(p, ctx).Replace("\\\n", " "))).Replace("|", "\\|").Trim())
                .ToList())
            .Where(r => r.Count > 0).ToList();
        if (rows.Count == 0) return "";
        var cols = rows.Max(r => r.Count);
        var sb = new StringBuilder();
        for (var i = 0; i < rows.Count; i++)
        {
            var cells = rows[i].Concat(Enumerable.Repeat("", cols - rows[i].Count));
            sb.Append("| ").Append(string.Join(" | ", cells)).Append(" |\n");
            if (i == 0) sb.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", cols))).Append('\n');
        }
        return sb.ToString();
    }
}
