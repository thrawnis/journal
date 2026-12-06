using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Journal.Services.Formats;

/// <summary>A section of a Word export: a heading (the day), optional italic meta lines, and Markdown content.</summary>
public record DocxSection(string Heading, IReadOnlyList<string> MetaLines, string Markdown, IReadOnlyList<ExportPhoto>? Photos = null);

/// <summary>
/// Writes Markdown (the app's dialect) as a real Word document: headings,
/// bold/italic/underline/strike, links, bulleted/numbered/task lists (nested),
/// quotes, code and tables. Built with the Open XML SDK; no Word needed.
/// </summary>
public static class DocxWriter
{
    private const int BulletAbstract = 1, DecimalAbstract = 2;

    public static byte[] Write(string title, string? subtitle, IEnumerable<DocxSection> sections)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body());
            AddStyles(main);
            var numbering = AddNumbering(main);
            var ctx = new Ctx(main, numbering);
            var body = main.Document.Body!;

            body.Append(Para("Title", new Run(new Text(title))));
            if (!string.IsNullOrEmpty(subtitle)) body.Append(Para("Subtitle", new Run(new Text(subtitle))));

            foreach (var s in sections)
            {
                body.Append(Para("Heading1", new Run(new Text(s.Heading))));
                foreach (var meta in s.MetaLines)
                    body.Append(Para("Meta", new Run(new RunProperties(new Italic()), new Text(meta) { Space = SpaceProcessingModeValues.Preserve })));
                WriteBlocks(MarkdownText.Parse(s.Markdown), body, ctx, 0, null);
                foreach (var photo in s.Photos ?? []) body.Append(Picture(main, photo, ++ctx.Pictures));
            }
            body.Append(new SectionProperties(new PageMargin { Top = 1200, Bottom = 1200, Left = 1300, Right = 1300 }));
            main.Document.Save();
        }
        return ms.ToArray();
    }

    private sealed class Ctx(MainDocumentPart main, Numbering numbering)
    {
        public MainDocumentPart Main { get; } = main;
        public Numbering Numbering { get; } = numbering;
        public uint Pictures { get; set; }
        private int _nextNum = 10;
        public int NewList(bool ordered, int start)
        {
            var id = _nextNum++;
            var inst = new NumberingInstance(new AbstractNumId { Val = ordered ? DecimalAbstract : BulletAbstract }) { NumberID = id };
            if (ordered)
                for (var lvl = 0; lvl < 9; lvl++)
                    inst.Append(new LevelOverride(new StartOverrideNumberingValue { Val = lvl == 0 ? start : 1 }) { LevelIndex = lvl });
            Numbering.Append(inst);
            return id;
        }
    }

    /// <summary>A photo on a paragraph of its own, at most the width of the text (6 inches).</summary>
    private static Paragraph Picture(MainDocumentPart main, ExportPhoto photo, uint n)
    {
        var part = main.AddImagePart(photo.ContentType == "image/png" ? ImagePartType.Png : ImagePartType.Jpeg);
        using (var s = new MemoryStream(photo.Bytes)) part.FeedData(s);
        const long emuPerPixel = 9525, maxWidth = 5_486_400;   // 6 inches
        long w = Math.Max(1, photo.Width) * emuPerPixel, h = Math.Max(1, photo.Height) * emuPerPixel;
        if (photo.Width <= 0 || photo.Height <= 0) { w = maxWidth; h = maxWidth * 3 / 4; }
        if (w > maxWidth) { h = h * maxWidth / w; w = maxWidth; }
        var rid = main.GetIdOfPart(part);
        var name = $"Photo {n}";
        var graphic = new DocumentFormat.OpenXml.Drawing.Graphic(new DocumentFormat.OpenXml.Drawing.GraphicData(
            new DocumentFormat.OpenXml.Drawing.Pictures.Picture(
                new DocumentFormat.OpenXml.Drawing.Pictures.NonVisualPictureProperties(
                    new DocumentFormat.OpenXml.Drawing.Pictures.NonVisualDrawingProperties { Id = n, Name = name },
                    new DocumentFormat.OpenXml.Drawing.Pictures.NonVisualPictureDrawingProperties()),
                new DocumentFormat.OpenXml.Drawing.Pictures.BlipFill(
                    new DocumentFormat.OpenXml.Drawing.Blip { Embed = rid },
                    new DocumentFormat.OpenXml.Drawing.Stretch(new DocumentFormat.OpenXml.Drawing.FillRectangle())),
                new DocumentFormat.OpenXml.Drawing.Pictures.ShapeProperties(
                    new DocumentFormat.OpenXml.Drawing.Transform2D(
                        new DocumentFormat.OpenXml.Drawing.Offset { X = 0, Y = 0 },
                        new DocumentFormat.OpenXml.Drawing.Extents { Cx = w, Cy = h }),
                    new DocumentFormat.OpenXml.Drawing.PresetGeometry(new DocumentFormat.OpenXml.Drawing.AdjustValueList())
                        { Preset = DocumentFormat.OpenXml.Drawing.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" });
        var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline(
            new DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent { Cx = w, Cy = h },
            new DocumentFormat.OpenXml.Drawing.Wordprocessing.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DocumentFormat.OpenXml.Drawing.Wordprocessing.DocProperties { Id = n, Name = name },
            new DocumentFormat.OpenXml.Drawing.Wordprocessing.NonVisualGraphicFrameDrawingProperties(
                new DocumentFormat.OpenXml.Drawing.GraphicFrameLocks { NoChangeAspect = true }),
            graphic)
            { DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0 };
        return Para("Normal", new Run(new Drawing(inline)));
    }

    private static Paragraph Para(string style, params OpenXmlElement[] content)
    {
        var p = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = style }));
        p.Append(content);
        return p;
    }

    private static void WriteBlocks(ContainerBlock container, OpenXmlElement body, Ctx ctx, int depth, (int numId, int level)? list)
    {
        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock h:
                    body.Append(Para($"Heading{Math.Clamp(h.Level, 1, 6)}", Inlines(h.Inline, ctx)));
                    break;
                case ParagraphBlock p:
                    var para = Para(list is null ? "Normal" : "ListParagraph", Inlines(p.Inline, ctx));
                    if (list is { } l)
                    {
                        para.ParagraphProperties!.Append(new NumberingProperties(
                            new NumberingLevelReference { Val = l.level }, new NumberingId { Val = l.numId }));
                        list = null;   // only the item's first paragraph carries the bullet
                    }
                    body.Append(para);
                    break;
                case ListBlock lb:
                    var start = int.TryParse(lb.OrderedStart, out var st) ? st : 1;
                    var numId = ctx.NewList(lb.IsOrdered, start);
                    foreach (var item in lb.OfType<ListItemBlock>())
                        WriteBlocks(item, body, ctx, depth + 1, (numId, Math.Min(depth, 8)));
                    break;
                case QuoteBlock q:
                    var quoteBody = new Body();
                    WriteBlocks(q, quoteBody, ctx, depth, null);
                    foreach (var qp in quoteBody.Elements<Paragraph>().ToList())
                    {
                        qp.Remove();
                        qp.ParagraphProperties ??= new ParagraphProperties();
                        qp.ParagraphProperties.ParagraphStyleId = new ParagraphStyleId { Val = "Quote" };
                        body.Append(qp);
                    }
                    break;
                case FencedCodeBlock or CodeBlock:
                    var code = (LeafBlock)block;
                    var lines = code.Lines.Lines.Take(code.Lines.Count).Select(x => x.ToString()).ToList();
                    var cp = Para("Code");
                    for (var i = 0; i < lines.Count; i++)
                    {
                        if (i > 0) cp.Append(new Run(new Break()));
                        cp.Append(new Run(new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve }));
                    }
                    body.Append(cp);
                    break;
                case ThematicBreakBlock:
                    body.Append(Para("Normal", new Run(new Text("* * *"))));
                    break;
                case Markdig.Extensions.Tables.Table t:
                    var table = new Table(new TableProperties(
                                                new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
                        new TableBorders(
                            new TopBorder { Val = BorderValues.Single, Size = 4 }, new LeftBorder { Val = BorderValues.Single, Size = 4 },
                            new BottomBorder { Val = BorderValues.Single, Size = 4 }, new RightBorder { Val = BorderValues.Single, Size = 4 },
                            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 })));
                    var columns = t.OfType<Markdig.Extensions.Tables.TableRow>().Select(r => r.Count).DefaultIfEmpty(1).Max();
                    table.Append(new TableGrid(Enumerable.Range(0, columns).Select(_ => new GridColumn { Width = (9000 / columns).ToString() })));
                    foreach (var row in t.OfType<Markdig.Extensions.Tables.TableRow>())
                    {
                        var tr = new TableRow();
                        foreach (var cell in row.OfType<Markdig.Extensions.Tables.TableCell>())
                        {
                            var tc = new TableCell();
                            WriteBlocks(cell, tc, ctx, depth, null);
                            if (!tc.Elements<Paragraph>().Any()) tc.Append(new Paragraph());
                            tr.Append(tc);
                        }
                        table.Append(tr);
                    }
                    body.Append(table);
                    break;
                case HtmlBlock html:
                    var text = MarkdownText.ToPlainText(string.Join("\n", html.Lines.Lines.Take(html.Lines.Count).Select(x => x.ToString())));
                    if (text.Length > 0) body.Append(Para("Normal", new Run(new Text(text))));
                    break;
                case ContainerBlock c:
                    WriteBlocks(c, body, ctx, depth, list);
                    break;
            }
        }
    }

    private record struct Fmt(bool Bold, bool Italic, bool Underline, bool Strike, bool Code, string? Link);

    private static OpenXmlElement[] Inlines(ContainerInline? inline, Ctx ctx)
    {
        var output = new List<OpenXmlElement>();
        if (inline is null) return [];
        var fmt = new Fmt();
        foreach (var i in inline) WriteInline(i, ref fmt, output, ctx);
        return output.ToArray();
    }

    private static void WriteInline(Inline i, ref Fmt fmt, List<OpenXmlElement> output, Ctx ctx)
    {
        switch (i)
        {
            case LiteralInline lit: Emit(lit.Content.ToString(), fmt, output, ctx); break;
            case CodeInline c: Emit(c.Content, fmt with { Code = true }, output, ctx); break;
            case HtmlEntityInline e: Emit(e.Transcoded.ToString(), fmt, output, ctx); break;
            case LineBreakInline lb:
                if (lb.IsHard) output.Add(new Run(new Break()));
                else Emit(" ", fmt, output, ctx);
                break;
            case TaskList task: Emit(task.Checked ? "☑ " : "☐ ", fmt, output, ctx); break;
            case HtmlInline html:
                var tag = html.Tag.Trim().ToLowerInvariant();
                if (tag is "<u>" or "<ins>") fmt = fmt with { Underline = true };
                else if (tag is "</u>" or "</ins>") fmt = fmt with { Underline = false };
                else if (tag.StartsWith("<br")) output.Add(new Run(new Break()));
                break;
            case AutolinkInline auto: Emit(auto.Url, fmt with { Link = auto.IsEmail ? "mailto:" + auto.Url : auto.Url }, output, ctx); break;
            case LinkInline link when !link.IsImage:
                var inner = fmt with { Link = link.Url };
                foreach (var child in link) WriteInline(child, ref inner, output, ctx);
                break;
            case LinkInline img:
                Emit($"[image: {img.Url}]", fmt, output, ctx);
                break;
            case EmphasisInline em:
                var f = fmt;
                if (em.DelimiterChar == '~') f = f with { Strike = true };
                else if (em.DelimiterCount >= 2) f = f with { Bold = true };
                else f = f with { Italic = true };
                foreach (var child in em) WriteInline(child, ref f, output, ctx);
                break;
            case ContainerInline c:
                foreach (var child in c) WriteInline(child, ref fmt, output, ctx);
                break;
        }
    }

    private static void Emit(string text, Fmt fmt, List<OpenXmlElement> output, Ctx ctx)
    {
        if (text.Length == 0) return;
        var rp = new RunProperties();
        if (fmt.Code) rp.Append(new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" });
        if (fmt.Bold) rp.Append(new Bold());
        if (fmt.Italic) rp.Append(new Italic());
        if (fmt.Strike) rp.Append(new Strike());
        if (fmt.Link is not null) rp.Append(new Color { Val = "1F5FAD" });
        if (fmt.Underline || fmt.Link is not null) rp.Append(new Underline { Val = UnderlineValues.Single });
        var run = new Run(rp, new Text(text) { Space = SpaceProcessingModeValues.Preserve });

        if (fmt.Link is not null && Uri.TryCreate(fmt.Link, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" or "mailto")
        {
            var rel = ctx.Main.AddHyperlinkRelationship(uri, true);
            output.Add(new Hyperlink(run) { Id = rel.Id });
        }
        else output.Add(run);
    }

    private static void AddStyles(MainDocumentPart main)
    {
        var part = main.AddNewPart<StyleDefinitionsPart>();
        Style P(string id, string name, string? basedOn, int? size = null, bool bold = false, bool italic = false,
                string? color = null, int? outline = null, int before = 0, int after = 120, string? font = null, int? indentLeft = null)
        {
            var ppr = new StyleParagraphProperties(new SpacingBetweenLines { Before = before.ToString(), After = after.ToString(), Line = "300", LineRule = LineSpacingRuleValues.Auto });
            if (outline is not null) ppr.Append(new OutlineLevel { Val = outline });
            if (indentLeft is not null) ppr.Append(new Indentation { Left = indentLeft.ToString() });
            var rpr = new StyleRunProperties();
            if (font is not null) rpr.Append(new RunFonts { Ascii = font, HighAnsi = font });
            if (bold) rpr.Append(new Bold());
            if (italic) rpr.Append(new Italic());
            if (color is not null) rpr.Append(new Color { Val = color });
            if (size is not null) rpr.Append(new FontSize { Val = (size * 2).ToString() });
            var s = new Style(new StyleName { Val = name }) { Type = StyleValues.Paragraph, StyleId = id };
            if (basedOn is not null) s.Append(new BasedOn { Val = basedOn });
            if (outline is not null || id is "Title" or "Quote") s.Append(new PrimaryStyle());
            s.Append(ppr, rpr);
            return s;
        }
        part.Styles = new Styles(
            new DocDefaults(new RunPropertiesDefault(new RunPropertiesBaseStyle(
                new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", EastAsia = "Calibri", ComplexScript = "Calibri" },
                new FontSize { Val = "22" }))),
            P("Normal", "Normal", null),
            P("Title", "Title", "Normal", size: 26, bold: true, color: "1F3864", after: 60),
            P("Subtitle", "Subtitle", "Normal", italic: true, color: "666666", after: 240),
            P("Heading1", "heading 1", "Normal", size: 16, bold: true, color: "1F3864", outline: 0, before: 360, after: 80),
            P("Heading2", "heading 2", "Normal", size: 14, bold: true, color: "2E5395", outline: 1, before: 240, after: 60),
            P("Heading3", "heading 3", "Normal", size: 12, bold: true, color: "2E5395", outline: 2, before: 200, after: 60),
            P("Heading4", "heading 4", "Normal", size: 11, bold: true, italic: true, outline: 3, before: 160),
            P("Heading5", "heading 5", "Normal", size: 11, bold: true, outline: 4, before: 120),
            P("Heading6", "heading 6", "Normal", size: 11, italic: true, outline: 5, before: 120),
            P("Meta", "Entry details", "Normal", italic: true, color: "666666", after: 80),
            P("Quote", "Quote", "Normal", italic: true, color: "444444", indentLeft: 720),
            P("Code", "Code", "Normal", font: "Consolas", indentLeft: 360),
            P("ListParagraph", "List Paragraph", "Normal", after: 40));
    }

    private static Numbering AddNumbering(MainDocumentPart main)
    {
        var part = main.AddNewPart<NumberingDefinitionsPart>();
        AbstractNum Abstract(int id, bool ordered)
        {
            var a = new AbstractNum(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel }) { AbstractNumberId = id };
            string[] bullets = ["•", "◦", "▪"];
            NumberFormatValues[] formats = [NumberFormatValues.Decimal, NumberFormatValues.LowerLetter, NumberFormatValues.LowerRoman];
            for (var lvl = 0; lvl < 9; lvl++)
            {
                a.Append(new Level(
                    new StartNumberingValue { Val = 1 },
                    new NumberingFormat { Val = ordered ? formats[lvl % 3] : NumberFormatValues.Bullet },
                    new LevelText { Val = ordered ? $"%{lvl + 1}." : bullets[lvl % 3] },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = (720 + 360 * lvl).ToString(), Hanging = "360" })
                ) { LevelIndex = lvl });
            }
            return a;
        }
        part.Numbering = new Numbering(Abstract(BulletAbstract, false), Abstract(DecimalAbstract, true));
        return part.Numbering;
    }
}
