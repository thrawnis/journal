using System.Net.Http.Json;
using System.Text.Json;

namespace Journal.Tests.Integration;

/// <summary>The printable book reads the JSON export, optionally of one journal.</summary>
[Collection("app")]
public class BookExportTests(TestApp app)
{
    [Fact]
    public async Task ExportsOneJournalWithOnlyItsDaysRatings()
    {
        var u = await app.NewUserAsync();
        var trip = (await (await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "Trip" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await u.Client.PutAsJsonAsync("/api/entries/2026-06-01", new { content = "On the road", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-06-02", new { content = "At home", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-06-01/tags", new { names = new[] { "Trip" } });
        await u.Client.PutAsJsonAsync("/api/entries/2026-06-01/mood", new { mood = 5 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-06-03/mood", new { mood = 2 });

        var all = await (await u.Client.GetAsync("/api/export?format=json")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, all.GetProperty("entries").GetArrayLength());   // the rated day without writing comes too

        var book = await (await u.Client.GetAsync($"/api/export?format=json&journal={trip}")).Content.ReadFromJsonAsync<JsonElement>();
        var only = Assert.Single(book.GetProperty("entries").EnumerateArray());
        Assert.Equal("#Trip\n\nOn the road", only.GetProperty("content").GetString()!.Trim());
        Assert.Equal(5, only.GetProperty("mood").GetInt32());

        // Another person's journal id finds nothing of theirs.
        var other = await app.NewUserAsync();
        var none = await (await other.Client.GetAsync($"/api/export?format=json&journal={trip}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, none.GetProperty("entries").GetArrayLength());
    }
}
