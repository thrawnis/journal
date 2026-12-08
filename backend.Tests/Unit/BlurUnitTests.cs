using Journal.Services;
using Journal.Services.Ai;

namespace Journal.Tests.Unit;

public class BlurUnitTests
{
    [Theory]
    [InlineData("a ||secret|| b", true)]
    [InlineData("||x||", true)]
    [InlineData("||two\nlines||", true)]
    [InlineData("|| spaced ||", false)]
    [InlineData("a || b || c", false)]
    [InlineData("||across\n\nparagraphs||", false)]
    [InlineData("| a | b |", false)]
    [InlineData("no marks", false)]
    public void FindsMarks(string md, bool expected) => Assert.Equal(expected, Blur.HasMarks(md));

    [Fact]
    public void StripsMarksForSnippets() =>
        Assert.Equal("I saw the doctor and the dentist.", Blur.StripMarks("I saw ||the doctor|| and ||the dentist||."));

    [Fact]
    public void KeepsOnlyQuotesFromTheTextOnChosenTopics()
    {
        const string md = "Breakfast. My therapist said it's anxiety. ||Old secret.|| Lunch with **Sam**.\n";
        var s = new BlurSuggestion(true, [
            new("My therapist said it's anxiety.", "mental"),
            new("My therapist said it's anxiety.", "mental"),   // a repeat
            new("Old secret.", "other"),                          // already blurred
            new("Lunch with Sam.", "other"),                       // not as written
            new("Breakfast.", "health"),                           // a topic that isn't chosen
            new("Something else entirely.", "mental"),            // not in the text
            new("Breakfast.", "gossip"),                           // no such topic
        ]);
        var clean = Blur.Clean(md, s, BlurTopics.Mental | BlurTopics.Other, new HashSet<string>());
        Assert.True(clean.Whole);
        Assert.Equal([new BlurPart("My therapist said it's anxiety.", "mental")], clean.Parts);

        var rejected = new HashSet<string> { "My therapist said it's anxiety.", Blur.WholeKey };
        var none = Blur.Clean(md, s, BlurTopics.All, rejected);
        Assert.False(none.Whole);
        Assert.Equal(["Breakfast."], none.Parts.Select(p => p.Quote));
    }

    [Fact]
    public void ReadsTheAisBlurReply()
    {
        var s = AiEntryProcessor.ParseBlur("{\"summary\":\"x\",\"blur\":{\"whole\":true,\"parts\":[{\"quote\":\"a b c\",\"topic\":\"health\"},{\"quote\":3},\"junk\"]}}");
        Assert.True(s.Whole);
        Assert.Equal([new BlurPart("a b c", "health")], s.Parts);
        Assert.False(AiEntryProcessor.ParseBlur("{\"summary\":\"x\"}").Any);
    }

    [Fact]
    public void AsksAboutBlurringOnlyWhenTopicsAreChosen()
    {
        Assert.DoesNotContain("Blur:", AiEntryProcessor.SystemPromptFor(BlurTopics.None));
        var p = AiEntryProcessor.SystemPromptFor(BlurTopics.Health | BlurTopics.Sexual);
        Assert.Contains("\"health\"", p);
        Assert.Contains("\"sexual\"", p);
        Assert.DoesNotContain("\"mental\"", p);
    }
}
