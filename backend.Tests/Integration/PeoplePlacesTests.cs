using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Models;
using Journal.Services.Ai;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>People &amp; places: tags the AI (or the person) marks as a person or a place.</summary>
[Collection("app")]
public class PeoplePlacesTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    private static Task<HttpResponseMessage> Save(TestApp.User u, string key, string content) =>
        u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion = 0 });
    private static async Task<List<JsonElement>> People(TestApp.User u) =>
        (await Json(await u.Client.GetAsync("/api/tags/people"))).EnumerateArray().ToList();
    private static async Task<int> TagId(TestApp.User u, string name) =>
        (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().First(t => t.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();

    [Fact]
    public async Task TheAiMarksPeopleAndPlacesWithCountsAndFirstAndLastEntries()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await Save(u, "2024-05-01", "Coffee with Sam in Lisbon.");
        await Save(u, "2025-02-03", "Sam again.");
        await u.Client.PostAsJsonAsync("/api/entries", new { period = "2019", title = "Lisbon year", content = "Lived in Lisbon." });
        foreach (var key in new[] { "2024-05-01", "2025-02-03" }) await u.Client.PostAsync($"/api/ai/entries/{key}/process", null);
        var year = (await Json(await u.Client.GetAsync("/api/entries/periods")))[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync($"/api/ai/entries/{year}/process", null)).StatusCode);

        var list = await People(u);
        Assert.Equal(["Sam", "Lisbon"], list.Select(p => p.GetProperty("name").GetString()));
        var sam = list[0];
        Assert.Equal("person", sam.GetProperty("kind").GetString());
        Assert.Equal(3, sam.GetProperty("count").GetInt32());
        Assert.Equal("2019", sam.GetProperty("first").GetString());
        Assert.Equal("2025-02-03", sam.GetProperty("last").GetString());
        Assert.Equal("place", list[1].GetProperty("kind").GetString());
        Assert.Equal(2, list[1].GetProperty("count").GetInt32());
        // Everyday topics aren't listed, but carry their kind in the tags list.
        var tags = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().ToList();
        Assert.Equal("topic", tags.First(t => t.GetProperty("name").GetString() == "daily life").GetProperty("kind").GetString());

        // Trashed entries don't count.
        await u.Client.DeleteAsync("/api/entries/2025-02-03");
        Assert.Equal("2024-05-01", (await People(u))[0].GetProperty("last").GetString());

        // Another person sees none of it.
        var other = await app.NewUserAsync();
        Assert.Empty(await People(other));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/tags/{sam.GetProperty("id").GetInt32()}/kind", new { kind = "topic" })).StatusCode);
    }

    [Fact]
    public async Task ThePersonsChoiceStandsAndDeletingAiDataUnmarksOnlyTheAis()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await Save(u, "2024-05-01", "Sam in Lisbon.");
        await u.Client.PutAsJsonAsync("/api/entries/2024-05-01/tags", new { names = new[] { "Grandma" } });
        await u.Client.PostAsync("/api/ai/entries/2024-05-01/process", null);
        var sam = await TagId(u, "Sam");
        var grandma = await TagId(u, "Grandma");

        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/tags/{sam}/kind", new { kind = "thing" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/tags/{sam}/kind", new { kind = "1" })).StatusCode);
        (await u.Client.PutAsJsonAsync($"/api/tags/{sam}/kind", new { kind = "topic" })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync($"/api/tags/{grandma}/kind", new { kind = "person" })).EnsureSuccessStatusCode();
        // Processing again doesn't undo the person's choice.
        await Save(u, "2024-05-01", "Sam in Lisbon, again.");
        await u.Client.PostAsync("/api/ai/entries/2024-05-01/process", null);
        Assert.Equal(["Grandma", "Lisbon"], (await People(u)).Select(p => p.GetProperty("name").GetString()).Order());

        Assert.Equal(HttpStatusCode.OK, (await u.Client.DeleteAsync("/api/ai/data")).StatusCode);
        Assert.Equal(["Grandma"], (await People(u)).Select(p => p.GetProperty("name").GetString()));
        Assert.True((await People(u))[0].GetProperty("byUser").GetBoolean());
    }

    [Fact]
    public async Task OlderTagsCanBeSortedByTheAiFromTheirNamesAlone()
    {
        var u = await app.NewUserAsync();
        var marker = "never-sent-" + Guid.NewGuid().ToString("N");
        await Save(u, "2024-05-01", marker);
        await u.Client.PutAsJsonAsync("/api/entries/2024-05-01/tags", new { names = new[] { "Alex", "Paris", "running", "Sam" } });
        // Not while AI is off.
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsync("/api/ai/people-places", null)).StatusCode);

        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        (await u.Client.PutAsJsonAsync($"/api/tags/{await TagId(u, "Sam")}/kind", new { kind = "topic" })).EnsureSuccessStatusCode();
        app.Ai.Clear();
        var r = await Json(await u.Client.PostAsync("/api/ai/people-places", null));
        Assert.Equal(1, r.GetProperty("people").GetInt32());
        Assert.Equal(1, r.GetProperty("places").GetInt32());
        Assert.False(app.Ai.SawText(marker));
        Assert.False(app.Ai.SawText("Sam"));  // the person said Sam isn't one: not even asked
        Assert.Equal(["Alex", "Paris"], (await People(u)).Select(p => p.GetProperty("name").GetString()).Order());
    }

    [Fact]
    public async Task MergingKeepsTheKind()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2024-05-01", "x");
        await u.Client.PutAsJsonAsync("/api/entries/2024-05-01/tags", new { names = new[] { "Samuel", "sam" } });
        var samuel = await TagId(u, "Samuel");
        await u.Client.PutAsJsonAsync($"/api/tags/{samuel}/kind", new { kind = "person" });
        (await u.Client.PostAsJsonAsync($"/api/tags/{samuel}/merge", new { intoId = await TagId(u, "sam") })).EnsureSuccessStatusCode();
        Assert.Equal("person", (await People(u)).Single().GetProperty("kind").GetString());
    }
}
