using Journal.Services.Formats;

namespace Journal.Tests.Unit;

public class MarkdownTextTests
{
    [Fact]
    public void PlainTextDropsFormattingButKeepsStructure()
    {
        var md = "# Morning\n\nI had **coffee** with *Sam* and <u>loved</u> it.\n\n- one\n- two\n  - nested\n\n1. first\n2. second\n\n> quoted\n";
        var plain = MarkdownText.ToPlainText(md);
        Assert.Contains("Morning", plain);
        Assert.Contains("I had coffee with Sam and loved it.", plain);
        Assert.Contains("- one", plain);
        Assert.Contains("  - nested", plain);
        Assert.Contains("1. first", plain);
        Assert.Contains("2. second", plain);
        Assert.Contains("> quoted", plain);
        Assert.DoesNotContain("**", plain);
        Assert.DoesNotContain("<u>", plain);
    }

    [Fact]
    public void TaskListsAndLinks()
    {
        var plain = MarkdownText.ToPlainText("- [x] done\n- [ ] todo\n\nSee [the site](https://example.com).");
        Assert.Contains("- [x] done", plain);
        Assert.Contains("- [ ] todo", plain);
        Assert.Contains("the site (https://example.com)", plain);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("Hello world", 2)]
    [InlineData("**Bold** and _italic_ — don't count marks", 6)]
    [InlineData("- one\n- two\n- three", 3)]
    public void CountsWords(string md, int words) => Assert.Equal(words, MarkdownText.WordCount(md));

    [Fact]
    public void PlainTextImportEscapesMarkdownCharacters()
    {
        var md = MarkdownText.FromPlainText("# not a heading\n2024. was a year\n*not bold* and a_b_c");
        var back = MarkdownText.ToPlainText(md);
        Assert.Contains("# not a heading", back);
        Assert.Contains("2024. was a year", back);
        Assert.Contains("*not bold* and a_b_c", back);
    }

    [Fact]
    public void PlainTextImportKeepsParagraphsLineBreaksAndLists()
    {
        var md = MarkdownText.FromPlainText("Line one\nline two\n\nNew paragraph\n\n- apples\n• pears\n1. first\n");
        Assert.Contains("Line one\\\nline two", md);
        Assert.Contains("\n\nNew paragraph\n\n", md);
        Assert.Contains("- apples", md);
        Assert.Contains("- pears", md);
        Assert.Contains("1. first", md);
        var plain = MarkdownText.ToPlainText(md);
        Assert.Contains("Line one\nline two", plain);
    }

    [Fact]
    public void EmptyInputsAreEmpty()
    {
        Assert.Equal("", MarkdownText.FromPlainText("   \n\n  "));
        Assert.Equal("", MarkdownText.ToPlainText("   "));
    }
}
