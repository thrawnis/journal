using System.IO.Compression;
using System.Text;
using Journal.Models;
using Journal.Services;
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
    public void RecognizesDateHeadings(string heading, int y, int m, int d) =>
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
    public void TheSameDayAppearingTwiceGivesTwoEntries()
    {
        var r = Parse("j.md", "# 2026-12-01\n\nMorning\n\n# 2026-12-02\n\nOther\n\n# December 1, 2026\n\nEvening\n");
        Assert.Equal(["Morning\n", "Evening\n", "Other\n"], r.Entries.Select(e => e.Markdown));
        Assert.Equal(["2026-12-01", "2026-12-01", "2026-12-02"], r.Entries.Select(e => e.Period.Key));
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
        new(new DateOnly(2026, 1, 1), "Things from this year without a day.\n", ["memories"], "A year.", DateTime.UtcNow, DateTime.UtcNow, DatePrecision.Year, Starred: true),
        new(new DateOnly(2026, 11, 1), "Packing.\n", [], null, DateTime.UtcNow, DateTime.UtcNow, DatePrecision.Month, "Moving *house* & [stuff] — part_2"),
        new(new DateOnly(2026, 11, 1), "A second entry for the same month.\n", ["work"], null, DateTime.UtcNow, DateTime.UtcNow, DatePrecision.Month, "Work: notes"),
        new(new DateOnly(2026, 11, 30), "A **bold** start with <u>underline</u> and *italics*.\n\n- milk\n- eggs\n\n1. one\n2. two\n", ["groceries", "Home Life"], "You shopped.", DateTime.UtcNow, DateTime.UtcNow, Starred: true, Mood: 4),
        new(new DateOnly(2026, 12, 1), "> A quote\n\nAnd a [link](https://example.com).\n", [], null, DateTime.UtcNow, DateTime.UtcNow),
        new(new DateOnly(2026, 12, 2), "Just one line, with ||a part that's blurred|| in it.\n", ["work"], "Work day.", DateTime.UtcNow, DateTime.UtcNow, Mood: 1, Blurred: true),
    ];

    private static void AssertSameDays(ImportParseResult r, bool checkFormatting, bool tags = true, bool summaries = true)
    {
        Assert.Equal(Sample.Select(s => s.Period), r.Entries.Select(e => e.Period));
        for (var i = 0; i < Sample.Count; i++)
        {
            Assert.Equal(Sample[i].Title, r.Entries[i].Title);
            Assert.Equal(MarkdownText.ToPlainText(Sample[i].Markdown), MarkdownText.ToPlainText(r.Entries[i].Markdown));
            if (checkFormatting) Assert.Equal(Sample[i].Markdown.Trim(), r.Entries[i].Markdown.Trim().Replace("(<https://example.com>)", "(https://example.com)"));
            if (tags) Assert.Equal(Sample[i].Tags, r.Entries[i].Tags);
            if (summaries) Assert.Equal(Sample[i].Summary, r.Entries[i].Summary);
            Assert.Equal(Sample[i].Starred, r.Entries[i].Starred);
            Assert.Equal(Sample[i].Blurred, r.Entries[i].Blurred);
            Assert.Equal(Sample[i].Mood, r.Entries[i].Mood);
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
        Assert.Contains("**bold**", r.Entries[3].Markdown);
        Assert.Contains("<u>underline</u>", r.Entries[3].Markdown);
        Assert.Contains("- milk", r.Entries[3].Markdown);
        Assert.Contains("2. two", r.Entries[3].Markdown);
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

    // ── Headings with part of a date, or a range ──

    [Theory]
    [InlineData("June 2019", "2019-06", null)]
    [InlineData("**June 2019**", "2019-06", null)]
    [InlineData("Sept. 2019", "2019-09", null)]
    [InlineData("2019-06", "2019-06", null)]
    [InlineData("2019", "2019", null)]
    [InlineData("June 2019 — Moving house", "2019-06", "Moving house")]
    [InlineData("2019: A year of changes", "2019", "A year of changes")]
    [InlineData("1998 - College", "1998", "College")]
    [InlineData("Summer 2019", "2019", "Summer 2019")]
    [InlineData("Winter 2019 – Snow", "2019", "Winter 2019 — Snow")]
    public void ReadsHeadingsWithPartOfADate(string heading, string period, string? title)
    {
        var h = JournalImport.ParseHeading(heading);
        Assert.NotNull(h);
        Assert.Equal(period, h.Period.Key);
        Assert.Equal(title, h.Title);
        Assert.NotNull(h.Note);   // pointed out on the review screen
    }

    [Theory]
    [InlineData("June 1–5, 2019", "2019-06-01/2019-06-05")]
    [InlineData("June 1-5, 2019", "2019-06-01/2019-06-05")]
    [InlineData("Saturday, June 1 to Monday, June 3, 2019", "2019-06-01/2019-06-03")]
    [InlineData("June 28 – July 3, 2019", "2019-06-28/2019-07-03")]
    [InlineData("2019-06-01 – 2019-06-05", "2019-06-01/2019-06-05")]
    [InlineData("6/1/2019 - 6/5/2019", "2019-06-01/2019-06-05")]
    [InlineData("1–5 June 2019", "2019-06-01/2019-06-05")]
    [InlineData("June–July 2019", "2019-06-01/2019-07-31")]
    [InlineData("2018–2019", "2018-01-01/2019-12-31")]
    [InlineData("Dec 30, 2018 - Jan 2, 2019", "2018-12-30/2019-01-02")]
    public void ReadsDateRangesAsRangeEntries(string heading, string period)
    {
        var h = JournalImport.ParseHeading(heading);
        Assert.NotNull(h);
        Assert.Equal(period, h.Period.Key);
        Assert.Equal(DatePrecision.Range, h.Period.Precision);
        Assert.Null(h.Title);
        Assert.Null(h.Note);   // nothing to check: the dates are all there
    }

    [Theory]
    [InlineData("June 1–5, 2019 — A trip", "2019-06-01/2019-06-05", "A trip")]
    [InlineData("June 28 – July 3, 2019 — Coast: day two", "2019-06-28/2019-07-03", "Coast: day two")]
    [InlineData("December 28, 2018 – January 3, 2019 - New year", "2018-12-28/2019-01-03", "New year")]
    [InlineData("2018–2019: Abroad", "2018-01-01/2019-12-31", "Abroad")]
    public void ReadsRangesWithATitle(string heading, string period, string title)
    {
        var h = JournalImport.ParseHeading(heading);
        Assert.Equal(period, h!.Period.Key);
        Assert.Equal(title, h.Title);
    }

    [Fact]
    public void RangeLabelsReadBack()
    {
        foreach (var (a, b) in new[] { (new DateOnly(2019, 6, 1), new DateOnly(2019, 6, 5)), (new DateOnly(2019, 6, 28), new DateOnly(2019, 7, 3)), (new DateOnly(2018, 12, 28), new DateOnly(2019, 1, 3)) })
        {
            var p = Period.Range(a, b);
            Assert.Equal(p, JournalImport.ParseHeading(p.Label)!.Period);
            Assert.True(Period.TryParse(p.Key, out var back));
            Assert.Equal(p, back);
        }
        Assert.Equal("June 1–5, 2019", Period.Range(new DateOnly(2019, 6, 1), new DateOnly(2019, 6, 5)).Label);
        Assert.False(Period.TryParse("2019-06-05/2019-06-01", out _));
        Assert.False(Period.TryParse("2019-06-05/2019-06-05", out _));
    }

    [Theory]
    [InlineData("Trip to Paris")]
    [InlineData("We moved in June 2019")]
    [InlineData("Chapter 12")]
    [InlineData("June 5–1, 2019")]
    [InlineData("1750")]
    [InlineData("2019-13")]
    public void OtherHeadingsArentDates(string heading) => Assert.Null(JournalImport.ParseHeading(heading));

    [Fact]
    public void WholeDatesStayDaysWithNothingToReview()
    {
        var h = JournalImport.ParseHeading("Wednesday, December 2, 2026");
        Assert.Equal(Period.Day(new DateOnly(2026, 12, 2)), h!.Period);
        Assert.Null(h.Note);
        Assert.Null(h.Title);
    }

    [Fact]
    public void MonthAndYearHeadingsThatOnlyGroupDaysAreNotEntries()
    {
        var r = Parse("j.md", "# 2019\n\n## June 2019\n\n### June 1, 2019\n\nA day.\n\n## July 2019\n\nSome notes about July.\n");
        Assert.Equal(["2019-06-01", "2019-07"], r.Entries.Select(e => e.Period.Key));
        Assert.Equal("Some notes about July.\n", r.Entries[1].Markdown);
        Assert.Equal("Only a month and year were given.", r.Entries[1].Note);
    }

    [Fact]
    public void SeveralEntriesForOneMonthStaySeparate()
    {
        var r = Parse("j.md", "# June 2019 — First\n\nOne.\n\n# 2019-06-10\n\nA day.\n\n# June 2019 — Second\n\nTwo.\n\n# June 2019\n\nThree.\n");
        Assert.Equal(["2019-06", "2019-06", "2019-06", "2019-06-10"], r.Entries.Select(e => e.Period.Key));
        Assert.Equal(["First", "Second", null], r.Entries.Take(3).Select(e => e.Title));
    }

    [Fact]
    public void PlainTextReadsRangesAndYears()
    {
        var r = Parse("j.txt", "June 1-5, 2019\n\nA trip.\n\n2020\n\nA whole year.\n");
        Assert.Equal(["2019-06-01/2019-06-05", "2020"], r.Entries.Select(e => e.Period.Key));
        Assert.Null(r.Entries[0].Title);
    }

    [Fact]
    public void FrontMatterCanGiveAMonthAndATitle()
    {
        var r = Parse("x.md", "---\ndate: 2019-06\ntitle: \"Moving\"\n---\n\nBoxes.\n");
        Assert.Equal("2019-06", r.Entries.Single().Period.Key);
        Assert.Equal("Moving", r.Entries[0].Title);
    }

    [Theory]
    [InlineData("*Mood: 3/5*", 3)]
    [InlineData("Mood: 5 out of 5", 5)]
    [InlineData("Mood: 2", 2)]
    [InlineData("Mood: 6/5", null)]
    public void ReadsRatings(string line, int? mood)
    {
        var r = Parse("j.md", $"# 2026-12-01\n\n{line}\n\nText.\n");
        Assert.Equal(mood, r.Entries[0].Mood);
        Assert.Equal(mood is null, r.Entries[0].Markdown.Contains("Mood"));
    }

    [Fact]
    public void ReadsStarsAndRatingsFromFrontMatterButNotForMonths()
    {
        var day = Parse("x.md", "---\ndate: 2024-05-06\nstarred: true\nmood: 2\n---\n\nText.\n").Entries[0];
        Assert.True(day.Starred);
        Assert.Equal(2, day.Mood);
        var month = Parse("x.md", "---\ndate: 2024-05\nstarred: true\nmood: 2\n---\n\nText.\n").Entries[0];
        Assert.True(month.Starred);
        Assert.Null(month.Mood);
    }

    [Fact]
    public void EntriesOfTheSameDayKeepTheirOwnStars()
    {
        var r = Parse("j.md", "# 2026-12-01\n\nMood: 2/5\n\nMorning\n\n# December 1, 2026\n\nStarred: yes\n\nEvening\n");
        Assert.Equal([false, true], r.Entries.Select(e => e.Starred));
        Assert.Equal(2, r.Entries[0].Mood);
    }
}
