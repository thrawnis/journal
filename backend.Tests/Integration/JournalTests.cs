using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Journals: tags of their own kind, with a color, that the AI never touches.</summary>
[Collection("app")]
public class JournalTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    private static Task<HttpResponseMessage> Save(TestApp.User u, string key, string content, int v = 0) =>
        u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion = v });
    private static async Task<JsonElement> NewJournal(TestApp.User u, string name, string? color = null)
    {
        var r = await u.Client.PostAsJsonAsync("/api/tags/journals", new { name, color });
        r.EnsureSuccessStatusCode();
        return await Json(r);
    }
    private static async Task<JsonElement> SetTags(TestApp.User u, string key, params string[] names) =>
        await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}/tags", new { names }));
    private static async Task<List<JsonElement>> Tags(TestApp.User u) => (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().ToList();

    private static async Task<HttpResponseMessage> Import(TestApp.User u, string name, byte[] content)
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(content), "file", name);
        form.Add(new StringContent("false"), "preview");
        form.Add(new StringContent("append"), "conflict");
        return await u.Client.PostAsync("/api/import", form);
    }

    [Fact]
    public async Task JournalsAreColoredTagsListedFirstThatStayWhenEmpty()
    {
        var u = await app.NewUserAsync();
        var work = await NewJournal(u, " Work ", "green");
        Assert.Equal("Work", work.GetProperty("name").GetString());
        Assert.Equal("green", work.GetProperty("color").GetString());
        Assert.Equal("blue", (await NewJournal(u, "Personal")).GetProperty("color").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "work" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "X", color = "chartreuse" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = " " })).StatusCode);

        // An empty journal isn't tidied away like an unused tag.
        await Save(u, "2026-03-01", "Meeting notes.");
        await SetTags(u, "2026-03-01", "alpha", "Work");
        var day = await SetTags(u, "2026-03-01", "alpha");
        Assert.Contains(await Tags(u), t => t.GetProperty("name").GetString() == "Work" && t.GetProperty("kind").GetString() == "journal");

        day = await SetTags(u, "2026-03-01", "zeta", "alpha", "Work", "Personal");
        Assert.Equal(["Personal", "Work", "alpha", "zeta"], day.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        var first = day.GetProperty("tags")[1];
        Assert.True(first.GetProperty("journal").GetBoolean());
        Assert.Equal("green", first.GetProperty("color").GetString());
        Assert.False(day.GetProperty("tags")[2].GetProperty("journal").GetBoolean());

        // Colors: only ours, only on journals, only your own.
        var workId = work.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PutAsJsonAsync($"/api/tags/{workId}/color", new { color = "purple" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/tags/{workId}/color", new { color = "#ff0000" })).StatusCode);
        var alpha = (await Tags(u)).First(t => t.GetProperty("name").GetString() == "alpha");
        Assert.Equal(JsonValueKind.Null, alpha.GetProperty("color").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/tags/{alpha.GetProperty("id").GetInt32()}/color", new { color = "red" })).StatusCode);
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/tags/{workId}/color", new { color = "red" })).StatusCode);
        Assert.Empty(await Tags(other));

        // The feed shows one journal through the tags filter.
        await Save(u, "2026-03-02", "Not work.");
        var feed = await Json(await u.Client.GetAsync($"/api/entries?tags={workId}"));
        Assert.Equal(["2026-03-01"], feed.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("date").GetString()));

        // An existing tag can become a journal (its entries are then in it), and back.
        var made = await NewJournal(u, "Alpha", "red");
        Assert.Equal(alpha.GetProperty("id").GetInt32(), made.GetProperty("id").GetInt32());
        (await u.Client.PutAsJsonAsync($"/api/tags/{made.GetProperty("id").GetInt32()}/kind", new { kind = "topic" })).EnsureSuccessStatusCode();
        alpha = (await Tags(u)).First(t => t.GetProperty("name").GetString() == "alpha");
        Assert.Equal("topic", alpha.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task TheAiNeverFilesEntriesIntoJournals()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await NewJournal(u, "Sam");   // the fake AI always suggests "Sam"
        var marker = "journal-ai-" + Guid.NewGuid().ToString("N");
        await Save(u, "2026-03-05", marker);
        app.Ai.Clear();
        await u.Client.PostAsync("/api/ai/entries/2026-03-05/process", null);
        Assert.True(app.Ai.SawText(marker));
        Assert.False(app.Ai.SawText("Known people and places: Sam"));
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-03-05"));
        Assert.DoesNotContain(day.GetProperty("tags").EnumerateArray(), t => t.GetProperty("name").GetString() == "Sam");
        Assert.Empty((await Json(await u.Client.GetAsync("/api/tags/people"))).EnumerateArray());
        await u.Client.DeleteAsync("/api/ai/data");
        Assert.Contains(await Tags(u), t => t.GetProperty("name").GetString() == "Sam" && t.GetProperty("kind").GetString() == "journal");
    }

    [Theory]
    [InlineData("json")]
    [InlineData("md")]
    [InlineData("zip")]
    [InlineData("docx")]
    [InlineData("txt")]
    public async Task JournalsGoThroughEveryExportAndComeBack(string format)
    {
        var u = await app.NewUserAsync();
        await NewJournal(u, "Work", "teal");
        await Save(u, "2026-03-01", "Filed.");
        await SetTags(u, "2026-03-01", "Work", "notes");
        var file = await (await u.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();

        var fresh = await app.NewUserAsync();
        (await Import(fresh, $"journal.{format}", file)).EnsureSuccessStatusCode();
        var day = await Json(await fresh.Client.GetAsync("/api/entries/2026-03-01"));
        var tags = day.GetProperty("tags").EnumerateArray().ToList();
        Assert.Equal(["Work", "notes"], tags.Select(t => t.GetProperty("name").GetString()));
        Assert.True(tags[0].GetProperty("journal").GetBoolean());
        Assert.False(tags[1].GetProperty("journal").GetBoolean());
        // JSON (the complete backup) keeps the color too.
        Assert.Equal(format == "json" ? "teal" : "blue", tags[0].GetProperty("color").GetString());
    }
}
