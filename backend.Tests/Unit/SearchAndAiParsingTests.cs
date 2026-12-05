using Journal.Services;
using Journal.Services.Ai;

namespace Journal.Tests.Unit;

public class SearchParsingTests
{
    [Fact]
    public void ParsesWordsPhrasesExclusionsAndTags()
    {
        var q = SearchService.ParseQuery("coffee \"long walk\" -rain #Family tag:work run*");
        Assert.Equal(["coffee", "long walk", "run*"], q.Include.Select(t => t.Text));
        Assert.Equal(["rain"], q.Exclude.Select(t => t.Text));
        Assert.Equal(["Family", "work"], q.Tags);
        Assert.NotNull(q.Include[2].Wildcard);
    }

    [Fact]
    public void BareWildcardsAreIgnored()
    {
        Assert.True(SearchService.ParseQuery("* ??").IsEmpty);
    }

    [Fact]
    public void FoldingIgnoresCaseAndAccentsKeepingPositions()
    {
        Assert.Equal("cafe creme", SearchService.Fold("Café Crème"));
        Assert.Equal("Café Crème".Length, SearchService.Fold("Café Crème").Length);
    }

    [Fact]
    public void FindsTermsAndWildcards()
    {
        var text = SearchService.Fold("I ran. Then running again, and a runner.");
        var plain = SearchService.ParseQuery("ran").Include[0];
        Assert.Single(SearchService.Find(text, plain));
        var wild = SearchService.ParseQuery("run*").Include[0];
        Assert.Equal(2, SearchService.Find(text, wild).Count);
        var single = SearchService.ParseQuery("r?n").Include[0];
        Assert.Single(SearchService.Find(text, single));
    }

    [Fact]
    public void SnippetsCentreOnTheFirstMatchWithHighlights()
    {
        var text = new string('x', 300) + " the needle here " + new string('y', 300);
        var hit = (text.IndexOf("needle", StringComparison.Ordinal), 6);
        var (snippet, ranges) = SearchService.Snippet(text, [hit]);
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
        var r = Assert.Single(ranges);
        Assert.Equal("needle", snippet.Substring(r[0], r[1]));
    }
}

public class AiParsingTests
{
    [Fact]
    public void ReadsSummaryAndTagsFromMessyReplies()
    {
        var (summary, tags) = AiEntryProcessor.ParseReply("Sure! ```json\n{\"summary\": \"You went hiking.\", \"tags\": [\"#Hiking\", \"Sam\", \"hiking\", \"\", \"outdoors\", \"a\", \"b\", \"c\"]}\n```");
        Assert.Equal("You went hiking.", summary);
        Assert.Equal(["Hiking", "Sam", "outdoors", "a", "b"], tags);
    }

    [Fact]
    public void ReadsPeopleAndPlaces()
    {
        var kinds = AiEntryProcessor.ParseNames("{\"people\": [\"Sam\", \"#Alex\", \"sam\", \"\", 3, \"A\", \"B\", \"C\", \"D\"], \"places\": [\"Lisbon\", \"Alex\", \"P1\", \"P2\", \"P3\"]}");
        Assert.Equal(["Sam", "Alex", "A", "B", "C", "Lisbon", "P1", "P2"], kinds.Keys.ToArray());
        Assert.Equal(Journal.Models.TagKind.Person, kinds["alex"]);
        Assert.Equal(Journal.Models.TagKind.Place, kinds["Lisbon"]);
        Assert.Empty(AiEntryProcessor.ParseNames("{\"summary\": \"x\"}"));
        Assert.Empty(AiEntryProcessor.ParseNames("nope"));
    }

    [Fact]
    public void UnreadableRepliesGiveNothing()
    {
        var (summary, tags) = AiEntryProcessor.ParseReply("I can't do that");
        Assert.Null(summary);
        Assert.Empty(tags);
        Assert.Null(AiClient.ExtractJson("{broken"));
    }

    [Fact]
    public void StripsThinkingBlocks()
    {
        Assert.Equal("Answer", AiClient.StripReasoning("<think>hmm\nlet me see</think>\nAnswer"));
        Assert.Equal("", AiClient.StripReasoning("<think>never closed"));
    }

    [Fact]
    public void ParsesSearchPlans()
    {
        var p = AiAskService.ParsePlan("{\"from\":\"2026-07-01\",\"to\":\"2026-06-01\",\"keywords\":[\"beach\",\"Beach\",\"swim\"]}");
        Assert.Equal(new DateOnly(2026, 6, 1), p.From);   // swapped into order
        Assert.Equal(new DateOnly(2026, 7, 1), p.To);
        Assert.Equal(["beach", "swim"], p.Keywords);
        var none = AiAskService.ParsePlan("{\"from\":null,\"to\":\"nope\",\"keywords\":[]}");
        Assert.Null(none.From);
        Assert.Null(none.To);
    }

    [Fact]
    public void QuestionWordsDropStopWords()
    {
        Assert.Equal(["Sam", "beach"], AiAskService.QuestionWords("When did I go to the beach with Sam?").OrderBy(x => x, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void FindsCitedDates()
    {
        Assert.Equal(new HashSet<string> { "2024-03-05", "2025-01-01" }, AiAskService.CitedDates("On [2024-03-05] and [2025-01-01], also 2023-01-01."));
        // Month and year entries are cited by their month or year.
        Assert.Equal(new HashSet<string> { "2019-06", "2018" }, AiAskService.CitedDates("You moved [2019-06], after [2018]; not [19]."));
    }

    [Fact]
    public void CosineSimilarityAndVectorBytes()
    {
        float[] a = [1, 0, 0], b = [0, 1, 0];
        Assert.Equal(1, Vectors.Cosine(a, a), 5);
        Assert.Equal(0, Vectors.Cosine(a, b), 5);
        Assert.Equal(0, Vectors.Cosine(a, [1, 2]), 5);
        Assert.Equal(a, Vectors.FromBytes(Vectors.ToBytes(a)));
    }

    [Fact]
    public void TagNormalisation()
    {
        Assert.Equal("Family time", TagService.Normalize("  #Family   time "));
        Assert.Equal("", TagService.Normalize("###"));
        Assert.Equal(40, TagService.Normalize(new string('a', 60)).Length);
    }

    [Fact]
    public void EntryNormalisation()
    {
        Assert.Equal("", EntryService.Normalize(" \n \n"));
        // Trailing double spaces are a Markdown line break, so they're kept; blank lines are emptied.
        Assert.Equal("a  \n\nb\n", EntryService.Normalize("\r\na  \r\n   \r\nb\n\n\n"));
    }
}
