using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Journal.Services.Formats;

namespace Journal.Tests.Unit;

public class DocxTests
{
    private static string RoundTrip(string markdown)
    {
        var bytes = DocxWriter.Write("Journal", null, [new DocxSection("Wednesday, December 2, 2026", [], markdown)]);
        return DocxReader.ToMarkdown(new MemoryStream(bytes));
    }

    [Fact]
    public void WritesAValidWordDocument()
    {
        var bytes = DocxWriter.Write("Journal", "Exported", [new DocxSection("Day", ["Tags: a"], "Hello **world**\n\n- a\n\n|a|b|\n|-|-|\n|1|2|\n\n> q\n\n```\ncode\n```")]);
        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var text = string.Concat(doc.MainDocumentPart!.Document!.Body!.Descendants<Text>().Select(t => t.Text));
        Assert.Contains("Hello world", text);
        Assert.Contains("Tags: a", text);
        var validator = new DocumentFormat.OpenXml.Validation.OpenXmlValidator();
        Assert.Empty(validator.Validate(doc).Select(e => e.Description + " @ " + e.Path?.XPath));
    }

    [Fact]
    public void KeepsInlineFormatting()
    {
        var md = RoundTrip("Plain **bold** *italic* <u>under</u> ~~gone~~ text.");
        Assert.Contains("**bold**", md);
        Assert.Contains("*italic*", md);
        Assert.Contains("<u>under</u>", md);
        Assert.Contains("~~gone~~", md);
    }

    [Fact]
    public void KeepsHeadingsListsAndQuotes()
    {
        var md = RoundTrip("## Plans\n\n- milk\n- eggs\n  - free range\n\n1. wake\n2. run\n\n> a quote\n");
        Assert.Contains("# Wednesday, December 2, 2026", md);
        Assert.Contains("## Plans", md);
        Assert.Contains("- milk", md);
        Assert.Contains("   - free range", md);
        Assert.Contains("1. wake", md);
        Assert.Contains("2. run", md);
        Assert.Contains("> a quote", md);
    }

    [Fact]
    public void SeparateNumberedListsRestartNumbering()
    {
        var md = RoundTrip("1. a\n2. b\n\nbreak\n\n1. c\n");
        Assert.Contains("1. c", md);
    }

    [Fact]
    public void KeepsLinks()
    {
        var md = RoundTrip("Visit [example](https://example.com/page) today.");
        Assert.Contains("[example](<https://example.com/page>)", md);
    }

    [Fact]
    public void KeepsLineBreaks()
    {
        var md = RoundTrip("first line\\\nsecond line");
        Assert.Contains("first line\\\nsecond line", md);
    }

    [Fact]
    public void ReadsWordFilesFromOtherApps()
    {
        // A minimal document like one Word/Google Docs would make: bold run, a bullet list via numbering.
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var numbering = main.AddNewPart<NumberingDefinitionsPart>();
            numbering.Numbering = new Numbering(
                new AbstractNum(new Level(new NumberingFormat { Val = NumberFormatValues.Bullet }, new LevelText { Val = "•" }) { LevelIndex = 0 }) { AbstractNumberId = 5 },
                new NumberingInstance(new AbstractNumId { Val = 5 }) { NumberID = 7 });
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("Normal "){ Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }), new Run(new RunProperties(new Bold()), new Text("strong"))),
                new Paragraph(new ParagraphProperties(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 7 })), new Run(new Text("item"))),
                new Paragraph(new ParagraphProperties(new OutlineLevel { Val = 1 }), new Run(new Text("Outline heading")))));
            main.Document.Save();
        }
        var md = DocxReader.ToMarkdown(new MemoryStream(ms.ToArray()));
        Assert.Contains("Normal **strong**", md);
        Assert.Contains("- item", md);
        Assert.Contains("## Outline heading", md);
    }

    [Fact]
    public void ParagraphsThatLookLikeMarkdownStayParagraphs()
    {
        var md = RoundTrip("\\# hashtag\n\n2026\\. a number");
        var plain = MarkdownText.ToPlainText(md);
        Assert.Contains("# hashtag", plain);
        Assert.Contains("2026. a number", plain);
    }
}
