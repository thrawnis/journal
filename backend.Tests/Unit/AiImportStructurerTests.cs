using Journal.Services.Ai;
using Journal.Services.Formats;

namespace Journal.Tests.Unit;

public class AiImportStructurerTests
{
    private static readonly string[] Doc =
    [
        "My travel diary",          // 0: before the first day
        "",
        "Monday 1st June",           // 2: heading
        "Tags: travel, Rome",        // 3
        "Flew to **Rome**.",         // 4
        "",
        "Tuesday — walked all day, and it rained.",   // 6: a day that starts mid-sentence
        "Still raining.",            // 7
    ];

    [Fact]
    public void NumbersLinesSkippingBlanksAndSplitsLongDocuments()
    {
        var chunks = AiImportStructurer.Chunks(Doc);
        Assert.Single(chunks);
        Assert.StartsWith("1| My travel diary\n3| Monday 1st June\n", chunks[0].text);
        Assert.DoesNotContain("2| ", chunks[0].text);

        var many = AiImportStructurer.Chunks(Enumerable.Range(0, 100).Select(i => new string('x', 100)).ToArray(), chunkChars: 1000);
        Assert.True(many.Count > 5);
        Assert.Equal(0, many[0].first);
        Assert.Equal(many[0].last + 1, many[1].first);   // nothing lost between parts
        Assert.Equal(99, many[^1].last);
    }

    [Fact]
    public void KeepsOnlyStartsInsideThePartWithRealDates()
    {
        var reply = "Sure! {\"days\":[{\"line\":3,\"date\":\"2026-06-01\",\"heading\":true},{\"line\":\"7\",\"date\":\"2026-06-02\"},"
            + "{\"line\":99,\"date\":\"2026-06-03\"},{\"line\":5,\"date\":\"June 4\"},{\"line\":6,\"date\":\"3026-01-01\"}]}";
        var starts = AiImportStructurer.ParseReply(reply, first: 0, last: 7);
        Assert.Equal([new(2, new DateOnly(2026, 6, 1), true), new(6, new DateOnly(2026, 6, 2), false)], starts);
        Assert.Empty(AiImportStructurer.ParseReply("no json here", 0, 7));
    }

    [Fact]
    public void CutsTheOriginalTextSoNothingIsRewordedOrLost()
    {
        var r = AiImportStructurer.Segment(Doc, [new(2, new DateOnly(2026, 6, 1), true), new(6, new DateOnly(2026, 6, 2), false)], []);
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal(["travel", "Rome"], r.Entries[0].Tags);
        Assert.Equal("Flew to **Rome**.", r.Entries[0].Markdown.Trim());
        Assert.Equal("Tuesday — walked all day, and it rained.\nStill raining.", r.Entries[1].Markdown.Trim());
        Assert.Equal("My travel diary\n", r.Undated);
    }

    [Fact]
    public void JoinsTwoPartsForTheSameDay()
    {
        var r = AiImportStructurer.Segment(Doc, [new(4, new DateOnly(2026, 6, 1), false), new(6, new DateOnly(2026, 6, 1), false)], []);
        var day = Assert.Single(r.Entries);
        Assert.Contains("Flew to", day.Markdown);
        Assert.Contains("Still raining.", day.Markdown);
    }

    [Fact]
    public void WithNoDaysFoundEverythingIsUndated()
    {
        var r = AiImportStructurer.Segment(Doc, [], []);
        Assert.Empty(r.Entries);
        Assert.Contains("Still raining.", r.Undated);
    }

    [Theory]
    [InlineData("md")]
    [InlineData("docx")]
    [InlineData("txt")]
    [InlineData("json")]
    public void TemplatesImportBack(string format)
    {
        var (bytes, _, fileName) = ImportTemplate.Make(format)!.Value;
        var parsed = JournalImport.Parse(fileName, new MemoryStream(bytes), null);
        var expected = ImportTemplate.Entries();
        Assert.Equal(expected.Count, parsed.Entries.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Period, parsed.Entries[i].Period);
            Assert.Equal(expected[i].Title, parsed.Entries[i].Title);
            Assert.Equal(expected[i].Tags, parsed.Entries[i].Tags);
        }
        Assert.Equal(Journal.Models.DatePrecision.Month, parsed.Entries[0].Precision);
        Assert.Equal(["example", "family"], parsed.Entries[2].Tags);
        Assert.Empty(parsed.Warnings);
    }

    [Fact]
    public void AiCanGiveMonthsYearsAndRanges()
    {
        var reply = """{"days":[{"line":1,"date":"2019-06","heading":true},{"line":3,"date":"2019","heading":false},{"line":4,"date":"2019-07-01","end":"2019-07-04","heading":true},{"line":6,"date":"2019-13"}]}""";
        var starts = AiImportStructurer.ParseReply(reply, 0, 6);
        Assert.Equal(3, starts.Count);
        Assert.Equal(Journal.Models.DatePrecision.Month, starts[0].Precision);
        Assert.Equal(Journal.Models.DatePrecision.Year, starts[1].Precision);
        Assert.Equal(new DateOnly(2019, 7, 4), starts[2].End);

        string[] lines = ["June 2019 — Moving house", "Boxes everywhere.", "Sometime that year we got a dog.", "Road trip, July 1-4", "Drove to the coast.", ""];
        var r = AiImportStructurer.Segment(lines, starts, []);
        Assert.Equal(["2019", "2019-06", "2019-07"], r.Entries.Select(e => e.Period.Key));
        var month = r.Entries[1];
        Assert.Equal("Moving house", month.Title);
        Assert.Equal("Boxes everywhere.\n", month.Markdown);
        Assert.NotNull(month.Note);
        Assert.Null(r.Entries[0].Title);   // no heading, no title
        Assert.Equal("Road trip, July 1-4", r.Entries[2].Title);
        Assert.Contains("July 1, 2019 – July 4, 2019", r.Entries[2].Note);
        Assert.Equal("Drove to the coast.\n", r.Entries[2].Markdown);
    }
}
