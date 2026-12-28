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
    public void SnippetsCenterOnTheFirstMatchWithHighlights()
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
        Assert.Equal(["Hiking", "Sam", "outdoors", "a", "b", "c"], tags);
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
        Assert.Equal("lookup", none.Approach);
    }

    [Fact]
    public void ParsesPlansThatSayWhatToRead()
    {
        var p = AiAskService.ParsePlan("""
            Sure! {"approach":"all","ranges":[{"from":"2024-01-01","to":"2024-12-31"},{"from":"2023-12-31","to":"2023-01-01"},{"from":"x","to":null}],
             "keywords":["run","gym"],"tags":["fitness"],"starred":true,"ratings":true,"detail":"summaries","focus":"exercise"}
            """);
        Assert.True(p.All);
        Assert.Equal(2, p.Ranges.Count);
        Assert.Equal(new DateOnly(2023, 1, 1), p.Ranges[1].From);   // swapped into order
        Assert.Equal(new DateOnly(2023, 1, 1), p.From);              // the whole span
        Assert.Equal(new DateOnly(2024, 12, 31), p.To);
        Assert.Equal(["fitness"], p.Tags);
        Assert.True(p.Starred && p.Ratings && p.Summaries);
        Assert.Equal("exercise", p.Focus);
        Assert.Equal(AiAskService.Plan.Fallback.Approach, AiAskService.ParsePlan("not json").Approach);
        // An open end leaves the span open.
        Assert.Null(AiAskService.ParsePlan("""{"ranges":[{"from":"2024-01-01","to":null}]}""").To);
    }

    [Fact]
    public void LongEntriesAreReadByTheirRelevantPassages()
    {
        var text = "Opening paragraph.\n\n" + string.Join("\n\n", Enumerable.Range(1, 40).Select(i => i == 25 ? "We hiked up the mountain today." : $"Filler paragraph {i} " + new string('z', 80)));
        var terms = new[] { SearchService.ParseQuery("hiked").Include[0] };
        var passages = AiAskService.Passages(text, terms, 400);
        Assert.StartsWith("Opening paragraph.", passages);
        Assert.Contains("We hiked up the mountain today.", passages);
        Assert.Contains("…", passages);
        Assert.True(passages.Length <= 410);
        Assert.Equal("Short.", AiAskService.Passages("Short.", terms, 400));
        Assert.Equal(400 + 1, AiAskService.Passages(new string('a', 1000), terms, 400).Length);   // nothing matches: the beginning
    }

    [Fact]
    public void FindsTheModelsContextSize()
    {
        var ps = """{"models":[{"name":"llama3.1:8b","model":"llama3.1:8b","context_length":8192},{"name":"qwen3:latest","model":"qwen3:latest","context_length":32768}]}""";
        Assert.Equal(8192, AiClient.OllamaLoadedContext(ps, "llama3.1:8b"));
        Assert.Equal(32768, AiClient.OllamaLoadedContext(ps, "qwen3"));
        Assert.Null(AiClient.OllamaLoadedContext(ps, "mistral"));
        Assert.Equal(16384, AiClient.OllamaModelfileContext("""{"parameters":"stop \"<|eot|>\"\nnum_ctx                        16384\ntemperature 0.7"}"""));
        Assert.Null(AiClient.OllamaModelfileContext("""{"parameters":"temperature 0.7"}"""));
        Assert.Equal(4096, AiClient.ContextTokensFrom("""{"default_generation_settings":{"n_ctx":4096}}"""));
        Assert.True(AiClient.Truncated(4090, 4096));
        Assert.False(AiClient.Truncated(3000, 4096));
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
    public void TagNormalization()
    {
        Assert.Equal("Family time", TagService.Normalize("  #Family   time "));
        Assert.Equal("", TagService.Normalize("###"));
        Assert.Equal(40, TagService.Normalize(new string('a', 60)).Length);
    }

    [Fact]
    public void EntryNormalization()
    {
        Assert.Equal("", EntryService.Normalize(" \n \n"));
        // Trailing double spaces are a Markdown line break, so they're kept; blank lines are emptied.
        Assert.Equal("a  \n\nb\n", EntryService.Normalize("\r\na  \r\n   \r\nb\n\n\n"));
    }
}

public class OidcUnitTests
{
    [Fact]
    public void PkceChallengeMatchesTheStandardsExample() =>
        // RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Journal.Auth.OidcClient.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Theory]
    [InlineData(true, "mfa")]
    [InlineData(true, "pwd", "otp")]
    [InlineData(true, "pwd", "hwk")]
    [InlineData(false, "pwd")]
    [InlineData(false, "otp")]
    [InlineData(false)]
    public void KnowsWhenTheProviderCheckedASecondFactor(bool expected, params string[] amr) =>
        Assert.Equal(expected, Journal.Auth.OidcClient.HadSecondFactor(amr));
}
