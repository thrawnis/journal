using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Journal.Tests.Integration;

/// <summary>[[links]] between entries, and "Mentioned in".</summary>
[Collection("app")]
public class LinkTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    private static Task<HttpResponseMessage> Save(TestApp.User u, string key, string content, int v = 0) =>
        u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion = v });
    private static async Task<List<string>> Mentions(TestApp.User u, string key) =>
        (await Json(await u.Client.GetAsync($"/api/entries/{key}/backlinks"))).EnumerateArray().Select(x => x.GetProperty("period").GetString()!).ToList();

    [Fact]
    public async Task EntriesLinkingToADayMonthOrTitleAreListed()
    {
        var u = await app.NewUserAsync();
        var move = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2019-06", title = "Moving  House", content = "Boxes." }));
        await Save(u, "2019-06-10", "Packed the kitchen.");
        await Save(u, "2019-06-11", "More of [[2019-06-10]], see [[moving house|the move]].");
        await Save(u, "2020-01-01", "A year since [[2019-06]].");
        await Save(u, "2020-01-02", "Nothing linked [here] or [[ ]].");
        await Save(u, "2020-01-03", "Code: `[[2019-06-10]]` still counts as written.");

        Assert.Equal(["2020-01-03", "2019-06-11"], await Mentions(u, "2019-06-10"));
        Assert.Equal(["2020-01-01", "2019-06-11"], await Mentions(u, move.GetProperty("id").GetString()!));
        var first = (await Json(await u.Client.GetAsync("/api/entries/2019-06-10/backlinks")))[1];
        Assert.Equal("More of [[2019-06-10]], see [[moving house|the move]].", first.GetProperty("snippet").GetString());
        // A day not written yet can still be mentioned.
        await Save(u, "2020-02-01", "Plans for [[2030-01-01]].");
        Assert.Equal(["2020-02-01"], await Mentions(u, "2030-01-01"));
        // Nothing links to itself.
        await Save(u, "2020-03-01", "Today is [[2020-03-01]].");
        Assert.Empty(await Mentions(u, "2020-03-01"));
    }

    [Fact]
    public async Task TitlesResolveToTheNewestEntryAndLinksStayPrivate()
    {
        var u = await app.NewUserAsync();
        await u.Client.PostAsJsonAsync("/api/entries", new { period = "2018", title = "Trip", content = "Old." });
        var newer = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2019-06", title = "Trip", content = "New." }));
        var found = await Json(await u.Client.GetAsync("/api/entries/by-title?title=%20trip%20"));
        Assert.Equal(newer.GetProperty("id").GetString(), found.GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/by-title?title=nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/entries/by-title?title=")).StatusCode);

        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync("/api/entries/by-title?title=Trip")).StatusCode);
        await Save(other, "2019-06-10", "Their [[2019-06-10]]... and [[Trip]].");
        await Save(u, "2019-06-11", "Mine: [[2019-06-10]].");
        Assert.Equal(["2019-06-11"], await Mentions(u, "2019-06-10"));
        Assert.Empty(await Mentions(u, newer.GetProperty("id").GetString()!));
    }
}
