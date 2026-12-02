using System.IO.Compression;
using System.Text;
using Journal.Services.Formats;

namespace Journal.Tests.Unit;

public class ImportExportTests
{
    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));
    private static ImportParseResult Parse(string name, string content, DateOnly? fallback = null) =>
        JournalImport.Parse(name, Text(content), fallback);

    [Theory]
    [InlineData("Wednesday, December 2, 2026", 2026, 12, 2)]
    [InlineData("2026-12-02", 2026, 12, 2)]
    [InlineData("2026-12-02 · Wednesday", 2026, 12, 2)]
    [InlineData("Wed, Dec 2nd, 2026", 2026, 12, 2)]
    [InlineData("December 2 2026", 2026, 12, 2)]
    [InlineData("2 December 2026", 2026, 12, 2)]
    [InlineData("12/2/2026", 2026, 12, 2)]
    [InlineData("2026/12/02", 2026, 12, 2)]
    [InlineData("Monday 1 January 2024", 2024, 1, 1)]
    public void RecognisesDateHeadings(string heading, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), JournalImport.ParseDateHeading(heading));

    [Theory]
    [InlineData("Trip to Paris")]
    [InlineData("We met on December 2, 2026 at the park")]
    [InlineData("2026")]
    [InlineData("")]
    [InlineData("13/45/2026")]
    public void IgnoresHeadingsThatArentDates(string heading) => Assert.Null(JournalImport.ParseDateHeading(heading));

    [Fact]
    public void SplitsMarkdownByDateHeadingsAndReadsMeta()
    {
        var r = Parse("journal.md", "# My Journal\n\n# Tuesday, December 1, 2026\n\n*Tags: work, family*\n\n*Summary: A good day.*\n\nWent to **work**.\n\n## Thoughts\n\nNice.\n\n# 2026-12-02\n\nSecond day.\n");
        Assert.Empty(r.Warnings);
        Assert.Equal(2, r.Entries.Count);
        var first = r.Entries[0];
        Assert.Equal(new DateOnly(2026, 12, 1), first.Date);
        Assert.Equal(["work", "family"], first.Tags);
        Assert.Equal("A good day.", first.Summary);
        Assert.Contains("Went to **work**.", first.Markdown);
        Assert.Contains("## Thoughts", first.Markdown);   // a non-date heading stays content
        Assert.Equal("Second day.\n", r.Entries[1].Markdown);
    }

    [Fact]
    public void HeadingsInsideCodeBlocksAreNotDays()
    {
        var r = Parse("j.md", "# 2026-12-01\n\n```\n# 2026-12-05\n```\n");
        Assert.Single(r.Entries);
        Assert.Contains("# 2026-12-05", r.Entries[0].Markdown);
    }

    [Fact]
    public void WarnsAboutSkippedTextBeforeTheFirstDate()
    {
        var long_ = string.Join("\n", Enumerable.Range(0, 6).Select(i => $"Introduction line {i}"));
        var r = Parse("j.md", long_ + "\n\n# 2026-12-01\n\nHi\n");
        Assert.Single(r.Entries);
        Assert.Single(r.Warnings);
    }

    [Fact]
    public void JoinsTheSameDayAppearingTwice()
    {
        var r = Parse("j.md", "# 2026-12-01\n\nMorning\n\n# 2026-12-02\n\nOther\n\n# December 1, 2026\n\nEvening\n");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("Morning\n\nEvening\n", r.Entries[0].Markdown);
    }

    [Fact]
    public void FileWithoutDatesUsesFileNameThenFallback()
    {
        Assert.Equal(new DateOnly(2025, 3, 4), Parse("notes 2025-03-04.md", "Just text").Entries[0].Date);
        Assert.Equal(new DateOnly(2020, 1, 1), Parse("notes.md", "Just text", new DateOnly(2020, 1, 1)).Entries[0].Date);
        var ex = Assert.Throws<ImportFormatException>(() => Parse("notes.md", "Just text"));
        Assert.Contains("No dates", ex.Message);
    }

    [Fact]
    public void ReadsFrontMatter()
    {
        var r = Parse("x.md", "---\ndate: 2024-05-06\ntags: [\"hiking\", trips]\nsummary: \"A walk\"\n---\n\nUp the hill.\n");
        var e = Assert.Single(r.Entries);
        Assert.Equal(new DateOnly(2024, 5, 6), e.Date);
        Assert.Equal(["hiking", "trips"], e.Tags);
        Assert.Equal("A walk", e.Summary);
        Assert.Equal("Up the hill.\n", e.Markdown);
    }

    [Fact]
    public void ReadsFrontMatterTagLists()
    {
        var r = Parse("x.md", "---\ndate: 2024-05-06T10:00:00\ntags:\n  - one\n  - two\n---\nText\n");
        Assert.Equal(["one", "two"], r.Entries[0].Tags);
    }

    [Fact]
    public void SplitsPlainTextByDateLines()
    {
        var r = Parse("j.txt", "JOURNAL\n\nTuesday, December 1, 2026\n==========================\n\nTags: a, b\n\nWent out. *Really*.\nCame back.\n\n2026-12-02\n\nSecond.\n");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal(["a", "b"], r.Entries[0].Tags);
        Assert.Equal("Went out. *Really*.\nCame back.", MarkdownText.ToPlainText(r.Entries[0].Markdown));
    }

    [Fact]
    public void ReadsZipsOfDailyFiles()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
            Add("2026/2026-12-01.md", "Day one");
            Add("2026/2026-12-02.txt", "Day *two*");
            Add("__MACOSX/2026/._2026-12-01.md", "junk");
            Add("photo.jpg", "binary");
            Add("undated.md", "No date here");
        }
        ms.Position = 0;
        var r = JournalImport.Parse("export.zip", ms, null);
        Assert.Equal(2, r.Entries.Count);
        Assert.Contains(r.Warnings, w => w.Contains("undated.md"));
        Assert.Contains("Day \\*two\\*", r.Entries[1].Markdown);
    }

    [Fact]
    public void RejectsUnknownFileTypes()
    {
        Assert.Throws<ImportFormatException>(() => Parse("x.pdf", "%PDF"));
        Assert.Throws<ImportFormatException>(() => JournalImport.Parse("x.zip", Text("not a zip"), null));
        Assert.Throws<ImportFormatException>(() => Parse("x.json", "{\"hello\":1}"));
    }

    [Fact]
    public void OldWordFilesGetAHelpfulWarning()
    {
        var r = JournalImport.Parse("old.doc", Text("x"), null);
        Assert.Empty(r.Entries);
        Assert.Contains(r.Warnings, w => w.Contains(".docx"));
    }

    // ── Every export format imports back to the same journal ──

    private static readonly List<ExportEntry> Sample =
    [
        new(new DateOnly(2026, 11, 30), "A **bold** start with <u>underline</u> and *italics*.\n\n- milk\n- eggs\n\n1. one\n2. two\n", ["groceries", "Home Life"], "You shopped.", DateTime.UtcNow, DateTime.UtcNow),
        new(new DateOnly(2026, 12, 1), "> A quote\n\nAnd a [link](https://example.com).\n", [], null, DateTime.UtcNow, DateTime.UtcNow),
        new(new DateOnly(2026, 12, 2), "Just one line.\n", ["work"], "Work day.", DateTime.UtcNow, DateTime.UtcNow),
    ];

    private static void AssertSameDays(ImportParseResult r, bool checkFormatting, bool tags = true, bool summaries = true)
    {
        Assert.Equal(Sample.Select(s => s.Date), r.Entries.Select(e => e.Date));
        for (var i = 0; i < Sample.Count; i++)
        {
            Assert.Equal(MarkdownText.ToPlainText(Sample[i].Markdown), MarkdownText.ToPlainText(r.Entries[i].Markdown));
            if (checkFormatting) Assert.Equal(Sample[i].Markdown.Trim(), r.Entries[i].Markdown.Trim().Replace("(<https://example.com>)", "(https://example.com)"));
            if (tags) Assert.Equal(Sample[i].Tags, r.Entries[i].Tags);
            if (summaries) Assert.Equal(Sample[i].Summary, r.Entries[i].Summary);
        }
    }

    [Fact]
    public void MarkdownExportRoundTrips()
    {
        var md = JournalExport.Markdown(Sample, new ExportOptions(true, true));
        var r = Parse("journal.md", md);
        Assert.Empty(r.Warnings);
        AssertSameDays(r, checkFormatting: true);
    }

    [Fact]
    public void JsonExportRoundTrips()
    {
        var r = JournalImport.Parse("journal.json", new MemoryStream(JournalExport.Json(Sample, new ExportOptions(true, true))), null);
        AssertSameDays(r, checkFormatting: true);
    }

    [Fact]
    public void ZipExportRoundTrips()
    {
        var r = JournalImport.Parse("journal.zip", new MemoryStream(JournalExport.Zip(Sample, new ExportOptions(true, true))), null);
        Assert.Empty(r.Warnings);
        AssertSameDays(r, checkFormatting: true);
    }

    [Fact]
    public void WordExportRoundTrips()
    {
        var r = JournalImport.Parse("journal.docx", new MemoryStream(JournalExport.Docx(Sample, new ExportOptions(true, true))), null);
        Assert.Empty(r.Warnings);
        AssertSameDays(r, checkFormatting: false);
        Assert.Contains("**bold**", r.Entries[0].Markdown);
        Assert.Contains("<u>underline</u>", r.Entries[0].Markdown);
        Assert.Contains("- milk", r.Entries[0].Markdown);
        Assert.Contains("2. two", r.Entries[0].Markdown);
    }

    [Fact]
    public void PlainTextExportRoundTripsTheWords()
    {
        var txt = JournalExport.PlainText(Sample, new ExportOptions(true, true));
        Assert.DoesNotContain("**", txt);
        var r = Parse("journal.txt", txt);
        Assert.Empty(r.Warnings);
        AssertSameDays(r, checkFormatting: false);
    }

    [Fact]
    public void ExportsLeaveOutTagsAndSummariesWhenAsked()
    {
        var md = JournalExport.Markdown(Sample, new ExportOptions(false, false));
        Assert.DoesNotContain("Tags:", md);
        Assert.DoesNotContain("Summary:", md);
        var r = Parse("journal.md", md);
        Assert.All(r.Entries, e => { Assert.Empty(e.Tags); Assert.Null(e.Summary); });
    }
}
