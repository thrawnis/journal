using Journal.Services;

namespace Journal.Tests.Unit;

public class JournalSectionTests
{
    private static readonly Dictionary<string, int> J = new() { ["work"] = 1, ["family"] = 2, ["road trips"] = 3, ["r&d_x"] = 4 };
    private static readonly Dictionary<int, string> Names = new() { [1] = "Work", [2] = "Family", [3] = "Road Trips", [4] = "R&D_x" };
    private static string Show(string text) => string.Join(" | ", JournalSections.Split(text, J).Select(s => $"{string.Join("+", s.Journals)}:{s.Text.Replace("\n", "/")}"));

    [Theory]
    [InlineData("Intro.\n\n#Work\n\nBudget.\n\n#family\nDinner.\n", ":Intro. | 1:Budget. | 2:Dinner.")]
    [InlineData("#Road  Trips #Work\n\nDrive.\n", "3+1:Drive.")]
    [InlineData("#Work\n#Family\n\nBoth lines.\n", "1: | 2:Both lines.")]
    [InlineData("\\#Work\n\nEscaped.\n", "1:Escaped.")]
    [InlineData("#R&amp;D\\_x\n\nLab.\n", "4:Lab.")]
    // Not hashtag lines: unknown names, other words on the line, a heading, inside a paragraph, list, quote or code block.
    [InlineData("#Wrok\n\nx", ":#Wrok//x")]
    [InlineData("#Work is hard\n", ":#Work is hard")]
    [InlineData("#Work #nope\n", ":#Work #nope")]
    [InlineData("# Work\n\nx", ":# Work//x")]
    [InlineData("text\n#Work\n", ":text/#Work")]
    [InlineData("- a\n\n  #Work\n", ":- a//  #Work")]
    [InlineData("> #Work\n", ":> #Work")]
    [InlineData("```\n\n#Work\n```\n\n#Family\n\ny", ":```//#Work/``` | 2:y")]
    [InlineData("", "")]
    public void AHashtagOnItsOwnLineStartsASection(string text, string expected) => Assert.Equal(expected, Show(text));

    [Fact]
    public void RenamingRewritesOnlyTheHashtagLines()
    {
        var text = "About #Work.\n\n#Work #Family\n\n#Work is hard\n\n```\n\n#Work\n```\n\n#work\n\nx\n";
        Assert.Equal("About #Work.\n\n#My\\_Job #Family\n\n#Work is hard\n\n```\n\n#Work\n```\n\n#My\\_Job\n\nx\n",
            JournalSections.Rewrite(text, J, 1, id => id == 1 ? "My_Job" : Names[id]));
        Assert.Equal(text, JournalSections.Rewrite(text, J, 3, id => "Zed"));
    }

    private static DayCombiner.Plan Combine(params (int[] ticked, string text)[] day) =>
        DayCombiner.Compose(day.Select(d => ((IReadOnlyList<int>)d.ticked, d.text)).ToList(), J, id => Names[id]);

    [Fact]
    public void EachJournalsWritingGoesUnderItsHashtag()
    {
        var p = Combine(([1], "Budget.\n"), ([], "Woke early.\n"), ([2], "Dinner.\n"), ([1], "Late call.\n"), ([2, 1], "Office party.\n"));
        Assert.Equal("Woke early.\n\n#Work\n\nBudget.\n\nLate call.\n\n#Family\n\nDinner.\n\n#Family #Work\n\nOffice party.\n", p.Content);
        Assert.Empty(p.Ticked);
        // What it wrote is read back the same.
        Assert.Equal(": Woke early.|1: Budget. Late call.|2: Dinner.|2+1: Office party.",
            string.Join("|", JournalSections.Split(p.Content, J).Select(s => $"{string.Join("+", s.Journals)}: {s.Text.Replace("\n\n", " ")}")));
    }

    [Fact]
    public void SectionsAlreadyThereAreKept()
    {
        var p = Combine(([1], "Standup.\n\n#Family\n\nSchool run.\n"), ([2], "Dinner.\n"));
        Assert.Equal("#Work\n\nStandup.\n\n#Family\n\nSchool run.\n\nDinner.\n", p.Content);
    }

    [Fact]
    public void NoHashtagsWhenItAllBelongsTogether()
    {
        Assert.Equal(("a\n\nb\n", 0), (Combine(([], "a\n"), ([], "b\n")).Content, Combine(([], "a"), ([], "b")).Ticked.Count));
        var work = Combine(([1], "a\n"), ([1], "b\n"));
        Assert.Equal("a\n\nb\n", work.Content);
        Assert.Equal([1], work.Ticked);
        // Nothing written, only (say) photos: the journals are ticked.
        Assert.Equal([1, 2], Combine(([1], ""), ([2], "")).Ticked);
    }

    [Fact]
    public void AJournalWithNoWritingThatDayKeepsItsHashtag() =>
        Assert.Equal("Plain.\n\n#Road Trips\n", Combine(([3], ""), ([], "Plain.\n")).Content);

    [Fact]
    public void AnOpenCodeBlockDoesntTakeInTheNextJournal()
    {
        var p = Combine(([1], "```\ncode\n"), ([2], "Dinner.\n"));
        Assert.Equal("1:```/code/``` | 2:Dinner.", Show(p.Content));
    }

    [Fact]
    public void ANameThatCantBeAHashtagIsSaid() =>
        Assert.Contains("Rename", DayCombiner.Compose([([9], "a"), ([], "b")], J, _ => "C #").Problem);
}
