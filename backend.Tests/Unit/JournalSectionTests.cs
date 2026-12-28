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
    public void WritingOfTheSameJournalGoesUnderOneHashtag()
    {
        Assert.Equal("a\n\nb\n", Combine(([], "a\n"), ([], "b\n")).Content);
        Assert.Equal("#Work\n\na\n\nb\n", Combine(([1], "a\n"), ([1], "b\n")).Content);
        // Nothing written, only (say) photos.
        Assert.Equal("#Work\n\n#Family\n", Combine(([1], ""), ([2], "")).Content);
        Assert.Equal("", Combine(([], ""), ([], "")).Content);
    }

    private static string File(string text, params int[] ids) => JournalSections.File(text, J, ids, id => Names[id]);

    [Fact]
    public void FilingWritesTheHashtagOverTextNoHashtagCovers()
    {
        Assert.Equal("#Work\n\nStandup.\n", File("Standup.\n", 1));
        Assert.Equal("#Work #Family\n\nStandup.\n\n#Work\n\nLate call.\n", File("Standup.\n\n#Work\n\nLate call.\n", 1, 2));
        // All covered already: only what's missing, at the end.
        Assert.Equal("#Work\n\nStandup.\n\n#Family\n", File("#Work\n\nStandup.\n", 1, 2));
        Assert.Equal("#Work\n\nStandup.\n", File("#Work\n\nStandup.\n", 1));
        Assert.Equal("#Work\n", File("", 1));
        Assert.Equal("Standup.\n", File("Standup.\n", 99));
        Assert.Equal("Standup.\n", JournalSections.File("Standup.\n", J, [1], _ => "C #x"));
    }

    [Fact]
    public void UnfilingNeedsTheWholeEntryInTheJournal()
    {
        string? Un(string text) => JournalSections.Unfile(text, J, 1, id => Names[id]) is { } t ? Journal.Services.EntryService.Normalize(t) : null;
        Assert.Equal("Standup.\n", Un("#Work\n\nStandup.\n"));
        Assert.Equal("#Family\n\nParty.\n", Un("#Work #Family\n\nParty.\n"));
        Assert.Equal("a\n\n#Family\n\nb\n", Un("#Work\n\na\n\n#Family #Work\n\nb\n"));
        Assert.Null(Un("Morning.\n\n#Work\n\nStandup.\n"));
        Assert.Null(Un("#Work\n\nStandup.\n\n#Family\n\nDinner.\n"));
        // Without its hashtag, "b" would become part of Family.
        Assert.Null(Un("#Family #Work\n\na\n\n#Work\n\nb\n"));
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
