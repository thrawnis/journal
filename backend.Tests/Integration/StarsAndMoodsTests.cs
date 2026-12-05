using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Starred entries, daily ratings, and the feed and search filters that use them.</summary>
[Collection("app")]
public class StarsAndMoodsTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<JsonElement> Save(TestApp.User u, string key, string content, int baseVersion = 0) =>
        (await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion }))).GetProperty("entry");

    private static async Task<JsonElement> Star(TestApp.User u, string key, bool starred = true) =>
        await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}/star", new { starred }));

    private static async Task<JsonElement> Rate(TestApp.User u, string date, int? mood) =>
        await Json(await u.Client.PutAsJsonAsync($"/api/entries/{date}/mood", new { mood }));

    private static async Task<Dictionary<string, int>> Moods(TestApp.User u) =>
        (await Json(await u.Client.GetAsync("/api/entries/moods"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("date").GetString()!, m => m.GetProperty("mood").GetInt32());

    private static async Task<List<string>> FeedDates(TestApp.User u, string query) =>
        (await Json(await u.Client.GetAsync("/api/entries?" + query))).GetProperty("entries").EnumerateArray()
            .Select(e => e.GetProperty("period").GetString()!).ToList();

    private static async Task<List<string>> SearchDates(TestApp.User u, string query) =>
        (await Json(await u.Client.GetAsync("/api/search?" + query))).GetProperty("results").EnumerateArray()
            .Select(e => e.GetProperty("period").GetString()!).ToList();

    [Fact]
    public async Task StarringDoesNotChangeTheVersionAndCanBeUndone()
    {
        var u = await app.NewUserAsync();
        var e = await Save(u, "2025-06-01", "A good day.");
        var starred = await Star(u, "2025-06-01");
        Assert.True(starred.GetProperty("starred").GetBoolean());
        Assert.Equal(e.GetProperty("version").GetInt32(), starred.GetProperty("version").GetInt32());
        // A save based on the version before starring still goes through.
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PutAsJsonAsync("/api/entries/2025-06-01", new { content = "A great day.", baseVersion = 1 })).StatusCode);
        Assert.True((await Json(await u.Client.GetAsync("/api/entries/2025-06-01"))).GetProperty("starred").GetBoolean());
        Assert.False((await Star(u, "2025-06-01", false)).GetProperty("starred").GetBoolean());

        var month = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2019-06", title = "Moving" }));
        Assert.True((await Star(u, month.GetProperty("id").GetString()!)).GetProperty("starred").GetBoolean());
    }

    [Fact]
    public async Task RatingsAreEncryptedValidatedAndListed()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-06-01", "Fine.");
        Assert.Equal(4, (await Rate(u, "2025-06-01", 4)).GetProperty("mood").GetInt32());
        // A day can be rated before anything is written.
        Assert.Equal(2, (await Rate(u, "2025-06-02", 2)).GetProperty("mood").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/entries/2025-06-01/mood", new { mood = 6 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/entries/2025-06-01/mood", new { mood = 0 })).StatusCode);

        // Ratings belong to the day (not to an entry), encrypted.
        var stored = await app.WithDb(db => db.DayRatings.Where(r => r.UserId == u.UserId).Select(r => r.MoodEncrypted).ToListAsync());
        Assert.Equal(2, stored.Count);
        Assert.All(stored, s => Assert.False(s is "4" or "2" || s.Length < 10));

        var moods = await Json(await u.Client.GetAsync("/api/entries/moods"));
        Assert.Equal([("2025-06-01", 4), ("2025-06-02", 2)], moods.EnumerateArray().Select(m => (m.GetProperty("date").GetString(), m.GetProperty("mood").GetInt32())));
        // Rating a day doesn't make an entry: it isn't in the feed, or "written" on the calendar.
        Assert.DoesNotContain("2025-06-02", await FeedDates(u, ""));
        Assert.Equal(0, await app.WithDb(db => db.Entries.CountAsync(e => e.UserId == u.UserId && e.EntryDate == new DateOnly(2025, 6, 2))));
        Assert.Equal(["2025-06-01"], (await Json(await u.Client.GetAsync("/api/entries/dates"))).EnumerateArray().Select(d => d.GetProperty("date").GetString()));

        Assert.Equal(JsonValueKind.Null, (await Rate(u, "2025-06-01", null)).GetProperty("mood").ValueKind);
        Assert.Single((await Json(await u.Client.GetAsync("/api/entries/moods"))).EnumerateArray());

        var other = await app.NewUserAsync();
        Assert.Equal(0, (await Json(await other.Client.GetAsync("/api/entries/moods"))).GetArrayLength());
    }

    [Fact]
    public async Task TheFeedFiltersByStarsKindsSeveralTagsAndMissingSummaries()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-01-01", "One.");
        await Save(u, "2025-01-02", "Two.");
        await Save(u, "2025-01-03", "Three.");
        await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-01", title = "January", content = "Month." }));
        await Star(u, "2025-01-02");
        await u.Client.PutAsJsonAsync("/api/entries/2025-01-01/tags", new { names = new[] { "a", "b" } });
        await u.Client.PutAsJsonAsync("/api/entries/2025-01-03/tags", new { names = new[] { "a" } });
        var tags = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("id").GetInt32());

        Assert.Equal(["2025-01-02"], await FeedDates(u, "starred=true"));
        Assert.Equal(["2025-01"], await FeedDates(u, "kind=periods"));
        Assert.Equal(["2025-01-03", "2025-01-02", "2025-01-01"], await FeedDates(u, "kind=days"));
        Assert.Equal(["2025-01-01"], await FeedDates(u, $"tags={tags["a"]},{tags["b"]}"));
        Assert.Equal(["2025-01-03", "2025-01-01"], await FeedDates(u, $"tags={tags["a"]}"));
        Assert.Equal(4, (await FeedDates(u, "noSummary=true")).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/entries?kind=weeks")).StatusCode);
    }

    [Fact]
    public async Task SearchFindsDaysByRatingAndStar()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-03-01", "Rough.");
        await Save(u, "2025-03-02", "Meh.");
        await Save(u, "2025-03-03", "Great.");
        await Save(u, "2024-03-01", "Rough last year.");
        await Rate(u, "2025-03-01", 1);
        await Rate(u, "2025-03-02", 2);
        await Rate(u, "2025-03-03", 5);
        await Rate(u, "2024-03-01", 1);
        await Star(u, "2025-03-03");

        Assert.Equal(["2025-03-02", "2025-03-01"], await SearchDates(u, "moodMin=1&moodMax=2&from=2025-01-01&to=2025-12-31"));
        Assert.Equal(["2025-03-03"], await SearchDates(u, "moodMin=4"));
        Assert.Equal(["2025-03-03"], await SearchDates(u, "starred=true"));
        Assert.Equal(["2025-03-01"], await SearchDates(u, "q=rough&moodMax=1&from=2025-01-01"));
        var hit = (await Json(await u.Client.GetAsync("/api/search?starred=true"))).GetProperty("results")[0];
        Assert.True(hit.GetProperty("starred").GetBoolean());
        Assert.Equal(5, hit.GetProperty("mood").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/search?moodMin=9")).StatusCode);
    }

    [Fact]
    public async Task StarsAndRatingsGoThroughExportAndImport()
    {
        var a = await app.NewUserAsync();
        await Save(a, "2025-04-01", "Written and rated.");
        await Rate(a, "2025-04-01", 3);
        await Star(a, "2025-04-01");
        await Rate(a, "2025-04-02", 5);   // rated only
        foreach (var format in new[] { "md", "json", "zip", "docx", "txt" })
        {
            var bytes = await (await a.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
            var b = await app.NewUserAsync();
            var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", $"j.{format}" }, { new StringContent("false"), "preview" } };
            Assert.Equal(HttpStatusCode.OK, (await b.Client.PostAsync("/api/import", form)).StatusCode);
            var day = await Json(await b.Client.GetAsync("/api/entries/2025-04-01"));
            Assert.True(day.GetProperty("starred").GetBoolean(), format);
            Assert.Equal("Written and rated.\n", day.GetProperty("content").GetString());
            var moods = await Moods(b);
            Assert.Equal(3, moods["2025-04-01"]);
            Assert.Equal(5, moods["2025-04-02"]);
            // The rated-only day comes back as a rating, not as an empty entry.
            Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync("/api/entries/2025-04-02")).StatusCode);
        }
    }

    [Fact]
    public async Task ImportingNeverClearsAStarOrReplacesARating()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-05-01", "Mine.");
        await Star(u, "2025-05-01");
        await Rate(u, "2025-05-01", 2);
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("# 2025-05-01\n\nMood: 5/5\n\nMine.\n")), "file", "j.md" }, { new StringContent("false"), "preview" } };
        await u.Client.PostAsync("/api/import", form);
        var day = await Json(await u.Client.GetAsync("/api/entries/2025-05-01"));
        Assert.True(day.GetProperty("starred").GetBoolean());
        Assert.Equal(2, (await Moods(u))["2025-05-01"]);
    }

    [Fact]
    public async Task RatingDaysIsASettingThatStartsOff()
    {
        var u = await app.NewUserAsync();
        Assert.False((await Json(await u.Client.GetAsync("/api/settings"))).GetProperty("moodEnabled").GetBoolean());
        var r = await Json(await u.Client.PutAsJsonAsync("/api/settings", new { moodEnabled = true }));
        Assert.True(r.GetProperty("moodEnabled").GetBoolean());
    }

    [Fact]
    public async Task SavedSearchesAreEncryptedAndPrivate()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/search/saved"))).GetArrayLength());
        var saved = await Json(await u.Client.PutAsJsonAsync("/api/search/saved", new[]
        {
            new { name = "Hard days in 2025", query = "moodMax=2&from=2025-01-01&to=2025-12-31" },
            new { name = "hard days in 2025", query = "q=duplicate" },
            new { name = "  ", query = "q=nameless" },
            new { name = "Sam", query = "q=Sam" },
        }));
        Assert.Equal(["Hard days in 2025", "Sam"], saved.EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(2, (await Json(await u.Client.GetAsync("/api/search/saved"))).GetArrayLength());
        var stored = await app.WithDb(db => db.Users.Where(x => x.Id == u.UserId).Select(x => x.SavedSearchesEncrypted).FirstAsync());
        Assert.DoesNotContain("Sam", stored);

        var other = await app.NewUserAsync();
        Assert.Equal(0, (await Json(await other.Client.GetAsync("/api/search/saved"))).GetArrayLength());
        var tooMany = Enumerable.Range(0, 31).Select(i => new { name = $"s{i}", query = "q=x" });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/search/saved", tooMany)).StatusCode);
    }
}
