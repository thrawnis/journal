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
        Assert.Equal(3, parsed.Entries.Count);
        Assert.Equal(new DateOnly(2026, 1, 1), parsed.Entries[0].Date);
        Assert.Equal(["example", "family"], parsed.Entries[1].Tags);
        Assert.Empty(parsed.Warnings);
    }
}
