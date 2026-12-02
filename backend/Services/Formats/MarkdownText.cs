using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Journal.Services.Formats;

/// <summary>
/// The app's Markdown dialect (what the editor writes): CommonMark plus
/// ~~strike~~, task lists, tables, autolinks, and inline &lt;u&gt; for underline.
/// Converts it to readable plain text (for .txt export, search, word counts
/// and AI input).
/// </summary>
public static partial class MarkdownText
{
    public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UsePipeTables()
        .UseAutoLinks()
        .Build();

    public static MarkdownDocument Parse(string markdown) => Markdown.Parse(markdown ?? "", Pipeline);

    public static string ToPlainText(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var sb = new StringBuilder();
        WriteBlocks(Parse(markdown), sb, "");
        return MultiBlank().Replace(sb.ToString().TrimEnd(), "\n\n");
    }

    public static int WordCount(string markdown)
    {
        var text = ToPlainText(markdown);
        return Words().Matches(text).Count;
    }

    private static void WriteBlocks(ContainerBlock container, StringBuilder sb, string indent)
    {
        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock h:
                    sb.Append(indent).Append(Inline(h.Inline)).Append("\n\n");
                    break;
                case ParagraphBlock p:
                    var text = Inline(p.Inline).Replace("\n", "\n" + indent);
                    sb.Append(indent).Append(text).Append("\n\n");
                    break;
                case ListBlock list:
                    var n = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        var marker = list.IsOrdered ? $"{n++}. " : "- ";
                        var task = item.Descendants<TaskList>().FirstOrDefault();
                        if (task is not null && item.FirstOrDefault() is ParagraphBlock first && first.Inline?.FirstChild == task)
                            marker += task.Checked ? "[x] " : "[ ] ";
                        var inner = new StringBuilder();
                        WriteBlocks(item, inner, "");
                        var lines = inner.ToString().TrimEnd().Split('\n');
                        var pad = new string(' ', marker.Length);
                        for (var i = 0; i < lines.Length; i++)
                        {
                            if (i == 0) sb.Append(indent).Append(marker).Append(lines[i].TrimStart()).Append('\n');
                            else if (lines[i].Length == 0) continue;
                            else sb.Append(indent).Append(pad).Append(lines[i]).Append('\n');
                        }
                    }
                    sb.Append('\n');
                    break;
                case QuoteBlock q:
                    var qsb = new StringBuilder();
                    WriteBlocks(q, qsb, "");
                    foreach (var line in qsb.ToString().TrimEnd().Split('\n'))
                        sb.Append(indent).Append("> ").Append(line).Append('\n');
                    sb.Append('\n');
                    break;
                case FencedCodeBlock or CodeBlock:
                    var code = (LeafBlock)block;
                    foreach (var line in code.Lines.Lines.Take(code.Lines.Count))
                        sb.Append(indent).Append("    ").Append(line.ToString()).Append('\n');
                    sb.Append('\n');
                    break;
                case ThematicBreakBlock:
                    sb.Append(indent).Append("* * *\n\n");
                    break;
                case Markdig.Extensions.Tables.Table table:
                    foreach (var row in table.OfType<Markdig.Extensions.Tables.TableRow>())
                    {
                        var cells = row.OfType<Markdig.Extensions.Tables.TableCell>()
                            .Select(c => { var s = new StringBuilder(); WriteBlocks(c, s, ""); return s.ToString().Trim(); });
                        sb.Append(indent).Append(string.Join(" | ", cells)).Append('\n');
                    }
                    sb.Append('\n');
                    break;
                case HtmlBlock html:
                    var raw = string.Join("\n", html.Lines.Lines.Take(html.Lines.Count).Select(l => l.ToString()));
                    var stripped = Tags().Replace(raw, "").Trim();
                    if (stripped.Length > 0) sb.Append(indent).Append(System.Net.WebUtility.HtmlDecode(stripped)).Append("\n\n");
                    break;
                case ContainerBlock c:
                    WriteBlocks(c, sb, indent);
                    break;
                case LeafBlock leaf when leaf.Inline is not null:
                    sb.Append(indent).Append(Inline(leaf.Inline)).Append("\n\n");
                    break;
            }
        }
    }

    public static string Inline(ContainerInline? inline)
    {
        if (inline is null) return "";
        var sb = new StringBuilder();
        foreach (var i in inline) WriteInline(i, sb);
        return sb.ToString();
    }

    private static void WriteInline(Markdig.Syntax.Inlines.Inline i, StringBuilder sb)
    {
        switch (i)
        {
            case LiteralInline lit: sb.Append(lit.Content.ToString()); break;
            case CodeInline code: sb.Append(code.Content); break;
            case LineBreakInline: sb.Append('\n'); break;
            case TaskList: break;
            case HtmlInline html:
                if (BrTag().IsMatch(html.Tag)) sb.Append('\n');
                break;
            case HtmlEntityInline ent: sb.Append(ent.Transcoded.ToString()); break;
            case AutolinkInline auto: sb.Append(auto.Url); break;
            case LinkInline link:
                var before = sb.Length;
                foreach (var c in link) WriteInline(c, sb);
                var label = sb.ToString(before, sb.Length - before);
                if (!link.IsImage && !string.IsNullOrEmpty(link.Url) && label != link.Url) sb.Append(" (").Append(link.Url).Append(')');
                break;
            case ContainerInline c:
                foreach (var child in c) WriteInline(child, sb);
                break;
        }
    }

    [GeneratedRegex(@"\n{3,}")] private static partial Regex MultiBlank();
    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’\-]*")] private static partial Regex Words();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"^<br\s*/?>$", RegexOptions.IgnoreCase)] private static partial Regex BrTag();

    /// <summary>Escapes inline characters so text reads literally as Markdown.</summary>
    public static string EscapeInline(string text) =>
        text.Replace("\\", "\\\\").Replace("&", "&amp;").Replace("*", "\\*").Replace("_", "\\_").Replace("`", "\\`")
            .Replace("<", "&lt;").Replace("[", "\\[").Replace("]", "\\]").Replace("~", "\\~");

    /// <summary>Escapes a whole line, including block markers at its start (#, >, 1., -, ===).</summary>
    public static string EscapeLine(string line) =>
        LeadingMarker().Replace(EscapeInline(line), m =>
            char.IsDigit(m.Value[0]) ? m.Value[..^1] + "\\" + m.Value[^1] : "\\" + m.Value);

    [GeneratedRegex(@"^(#|>|\d+[.)](?=\s)|[-+](?=\s)|=+$|-{3,}$)")] private static partial Regex LeadingMarker();
    [GeneratedRegex(@"^(\s*)(?:[-*•]|(\d+)[.)])\s+(.*)$")] private static partial Regex PlainListItem();

    /// <summary>
    /// Plain text as Markdown: blank lines separate paragraphs, single line
    /// breaks are kept, and lines that look like list items ("- ", "• ", "1. ")
    /// become lists. Everything else is escaped so it reads exactly as typed.
    /// </summary>
    public static string FromPlainText(string text)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        var state = 0;   // 0 = between blocks, 1 = in a paragraph, 2 = in a list
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                if (state != 0) sb.Append("\n\n");
                state = 0;
                continue;
            }
            var item = PlainListItem().Match(line);
            if (item.Success)
            {
                if (state == 1) sb.Append("\n\n");
                var depth = Math.Min(item.Groups[1].Value.Replace("\t", "  ").Length / 2, 4);
                sb.Append(new string(' ', depth * 3))
                  .Append(item.Groups[2].Success ? item.Groups[2].Value + ". " : "- ")
                  .Append(EscapeInline(item.Groups[3].Value)).Append('\n');
                state = 2;
                continue;
            }
            if (state == 2) sb.Append('\n');
            if (state == 1) sb.Append("\\\n");   // hard line break inside a paragraph
            sb.Append(EscapeLine(line.TrimStart()));
            state = 1;
        }
        var result = MultiBlank().Replace(sb.ToString(), "\n\n").Trim();
        return result.Length == 0 ? "" : result + "\n";
    }
}
