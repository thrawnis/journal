using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Journal.Tests.Integration;

/// <summary>Reviews: counts and lists for a week, month or year, without entry text.</summary>
[Collection("app")]
public class ReviewTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<JsonElement>(); }

    [Fact]
    public async Task SumsUpAMonth()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-11-01", new { content = "one two three", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-11-02", new { content = "four five", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-11-03", new { content = "six", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-11-10", new { content = "seven eight", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-30", new { content = "last month here", baseVersion = 0 });
        await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2026-11", title = "November", content = "a month entry" }));
        (await u.Client.PutAsJsonAsync("/api/entries/2026-11-02/tags", new { names = new[] { "hiking", "Sam" } })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync("/api/entries/2026-11-10/tags", new { names = new[] { "hiking" } })).EnsureSuccessStatusCode();
        var sam = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().First(t => t.GetProperty("name").GetString() == "Sam").GetProperty("id").GetInt32();
        (await u.Client.PutAsJsonAsync($"/api/tags/{sam}/kind", new { kind = "person" })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync("/api/entries/2026-11-03/star", new { starred = true })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync("/api/entries/2026-11-01/mood", new { mood = 4 })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync("/api/entries/2026-11-02/mood", new { mood = 5 })).EnsureSuccessStatusCode();

        var r = await Json(await u.Client.GetAsync("/api/review?from=2026-11-01&to=2026-11-30&compareFrom=2026-10-01&compareTo=2026-10-31"));
        Assert.Equal(30, r.GetProperty("days").GetInt32());
        Assert.Equal(4, r.GetProperty("daysWritten").GetInt32());
        Assert.Equal(5, r.GetProperty("entries").GetInt32());   // four days and the month
        Assert.Equal(11, r.GetProperty("words").GetInt32());
        Assert.Equal(3, r.GetProperty("longestStreak").GetInt32());
        Assert.Equal(4, r.GetProperty("perDay").GetArrayLength());
        Assert.Equal("hiking", r.GetProperty("tags")[0].GetProperty("name").GetString());
        Assert.Equal(2, r.GetProperty("tags")[0].GetProperty("count").GetInt32());
        Assert.Equal("Sam", r.GetProperty("people")[0].GetProperty("name").GetString());
        Assert.Equal("2026-11-03", Assert.Single(r.GetProperty("starred").EnumerateArray()).GetProperty("period").GetString());
        Assert.Equal(4.5, r.GetProperty("averageMood").GetDouble());
        Assert.Equal(1, r.GetProperty("moods").GetProperty("5").GetInt32());
        Assert.Equal(1, r.GetProperty("previous").GetProperty("daysWritten").GetInt32());
        // Counts and names only: never what was written.
        var raw = r.GetRawText();
        Assert.DoesNotContain("one two three", raw);
        Assert.DoesNotContain("a month entry", raw);
    }

    [Fact]
    public async Task ChecksTheDatesAndSeesOnlyYourOwn()
    {
        var u = await app.NewUserAsync();
        var other = await app.NewUserAsync();
        await other.Client.PutAsJsonAsync("/api/entries/2026-11-05", new { content = "theirs", baseVersion = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/review?from=2026-11-30&to=2026-11-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/review?from=2024-01-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/review?from=nov&to=2026-11-01")).StatusCode);
        var r = await Json(await u.Client.GetAsync("/api/review?from=2026-11-01&to=2026-11-30"));
        Assert.Equal(0, r.GetProperty("entries").GetInt32());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("previous").ValueKind);
    }

    [Fact]
    public async Task LeavesOutHiddenPrivateJournals()
    {
        var u = await app.NewUserAsync();
        var diary = (await Json(await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "Diary" }))).GetProperty("id").GetInt32();
        await u.Client.PutAsJsonAsync("/api/entries/2026-11-05", new { content = "secret words", baseVersion = 0 });
        (await u.Client.PutAsJsonAsync("/api/entries/2026-11-05/tags", new { names = new[] { "Diary" } })).EnsureSuccessStatusCode();
        Assert.Equal("Diary", (await Json(await u.Client.GetAsync("/api/review?from=2026-11-01&to=2026-11-30"))).GetProperty("journals")[0].GetProperty("name").GetString());
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();
        var r = await Json(await u.Client.GetAsync("/api/review?from=2026-11-01&to=2026-11-30"));
        Assert.Equal(0, r.GetProperty("entries").GetInt32());
        Assert.Equal(0, r.GetProperty("journals").GetArrayLength());
    }
}
