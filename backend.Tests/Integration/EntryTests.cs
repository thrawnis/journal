using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

[Collection("app")]
public class EntryTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<JsonElement> Save(TestApp.User u, string date, string content, int baseVersion)
    {
        var r = await u.Client.PutAsJsonAsync($"/api/entries/{date}", new { content, baseVersion });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("entry");
    }

    [Fact]
    public async Task CreatesReadsAndUpdatesADay()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/2026-12-02")).StatusCode);
        var e = await Save(u, "2026-12-02", "Hello **world**", 0);
        Assert.Equal(1, e.GetProperty("version").GetInt32());
        Assert.Equal(2, e.GetProperty("wordCount").GetInt32());
        var e2 = await Save(u, "2026-12-02", "Hello **world**, again", 1);
        Assert.Equal(2, e2.GetProperty("version").GetInt32());
        var got = await Json(await u.Client.GetAsync("/api/entries/2026-12-02"));
        Assert.Equal("Hello **world**, again\n", got.GetProperty("content").GetString());
    }

    [Fact]
    public async Task SavingTheSameTextChangesNothing()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-12-03", "Same", 0);
        var r = await Json(await u.Client.PutAsJsonAsync("/api/entries/2026-12-03", new { content = "Same\n\n", baseVersion = 1 }));
        Assert.Equal("unchanged", r.GetProperty("status").GetString());
        Assert.Equal(1, r.GetProperty("entry").GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task EditsFromAnOutOfDateDeviceAreRefusedNotLost()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-12-04", "Version one", 0);
        await Save(u, "2026-12-04", "Version two (phone)", 1);
        var stale = await u.Client.PutAsJsonAsync("/api/entries/2026-12-04", new { content = "Version two (laptop)", baseVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var body = await Json(stale);
        Assert.Equal("Version two (phone)\n", body.GetProperty("current").GetProperty("content").GetString());
        Assert.Equal(2, body.GetProperty("current").GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task TwoDevicesCreatingTheSameNewDayConflict()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-12-05", "First", 0);
        var second = await u.Client.PutAsJsonAsync("/api/entries/2026-12-05", new { content = "Second", baseVersion = 0 });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task ContentIsEncryptedAtRest()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-12-06", "my secret diary text", 0);
        var raw = await app.WithDb(db => db.Entries.Where(e => e.UserId == u.UserId).Select(e => e.ContentEncrypted).SingleAsync());
        Assert.StartsWith("v1.", raw);
        Assert.DoesNotContain("secret", raw);
    }

    [Fact]
    public async Task UsersCannotSeeEachOthersJournals()
    {
        var a = await app.NewUserAsync();
        var b = await app.NewUserAsync();
        await Save(a, "2026-12-07", "Alice only", 0);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync("/api/entries/2026-12-07")).StatusCode);
        var feed = await Json(await b.Client.GetAsync("/api/entries"));
        Assert.Empty(feed.GetProperty("entries").EnumerateArray());
        var search = await Json(await b.Client.GetAsync("/api/search?q=Alice"));
        Assert.Empty(search.GetProperty("results").EnumerateArray());
        // b writing the same date makes b's own entry, leaving a's alone.
        await Save(b, "2026-12-07", "Bob's day", 0);
        var aDay = await Json(await a.Client.GetAsync("/api/entries/2026-12-07"));
        Assert.Equal("Alice only\n", aDay.GetProperty("content").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync("/api/entries/2026-12-08")).StatusCode);
    }

    [Fact]
    public async Task FeedPagesNewestFirstAndSkipsEmptyDays()
    {
        var u = await app.NewUserAsync();
        for (var d = 1; d <= 25; d++) await Save(u, $"2026-01-{d:00}", $"Day {d}", 0);
        await u.Client.PutAsJsonAsync("/api/entries/2026-02-01", new { content = "   ", baseVersion = 0 });
        var p1 = await Json(await u.Client.GetAsync("/api/entries?limit=10"));
        var dates = p1.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("date").GetString()).ToList();
        Assert.Equal("2026-01-25", dates[0]);
        Assert.Equal(10, dates.Count);
        Assert.True(p1.GetProperty("hasMore").GetBoolean());
        var before = p1.GetProperty("nextBefore").GetString();
        var p3 = await Json(await u.Client.GetAsync($"/api/entries?limit=20&before={before}"));
        Assert.Equal(15, p3.GetProperty("entries").GetArrayLength());
        Assert.False(p3.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task EarlierVersionsAreKeptAndCanBeRestored()
    {
        var u = await app.NewUserAsync();
        var original = string.Join(" ", Enumerable.Repeat("precious words", 50));
        await Save(u, "2026-03-01", original, 0);
        await Save(u, "2026-03-01", "oops", 1);   // a big deletion always keeps a revision
        var revs = await Json(await u.Client.GetAsync("/api/entries/2026-03-01/revisions"));
        var rev = revs.EnumerateArray().Single();
        Assert.StartsWith("precious words", rev.GetProperty("preview").GetString());
        var full = await Json(await u.Client.GetAsync($"/api/entries/2026-03-01/revisions/{rev.GetProperty("id").GetInt64()}"));
        Assert.Equal(original + "\n", full.GetProperty("content").GetString());
        var restored = await Json(await u.Client.PostAsync($"/api/entries/2026-03-01/revisions/{rev.GetProperty("id").GetInt64()}/restore", null));
        Assert.Equal(original + "\n", restored.GetProperty("content").GetString());
        // Restoring kept "oops" as a revision too.
        Assert.Equal(2, (await Json(await u.Client.GetAsync("/api/entries/2026-03-01/revisions"))).GetArrayLength());
        var raw = await app.WithDb(db => db.EntryRevisions.Where(r => r.UserId == u.UserId).Select(r => r.ContentEncrypted).ToListAsync());
        Assert.All(raw, c => Assert.DoesNotContain("precious", c));
    }

    [Fact]
    public async Task SmallEditsDontCreateARevisionEveryKeystroke()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-03-02", "Typing a", 0);
        await Save(u, "2026-03-02", "Typing ab", 1);   // first change: older text kept
        await Save(u, "2026-03-02", "Typing abc", 2);
        await Save(u, "2026-03-02", "Typing abcd", 3);
        Assert.Equal(1, (await Json(await u.Client.GetAsync("/api/entries/2026-03-02/revisions"))).GetArrayLength());
    }

    [Fact]
    public async Task DeletingADayMovesItToTheTrashAndDeletingForeverRemovesItsRevisions()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-03-03", "long text here to delete later", 0);
        await Save(u, "2026-03-03", "x", 1);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync("/api/entries/2026-03-03")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/2026-03-03")).StatusCode);
        Assert.Equal(1, await app.WithDb(db => db.EntryRevisions.CountAsync(r => r.UserId == u.UserId)));
        Assert.Equal(HttpStatusCode.OK, (await u.Client.DeleteAsync("/api/trash")).StatusCode);
        Assert.Equal(0, await app.WithDb(db => db.EntryRevisions.CountAsync(r => r.UserId == u.UserId)));
    }

    [Fact]
    public async Task RejectsBadDatesAndHugeEntries()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/entries/12-02-2026")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/entries/1700-01-01", new { content = "x", baseVersion = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/entries/2026-01-01", new { content = new string('a', 1_000_001), baseVersion = 0 })).StatusCode);
    }

    [Fact]
    public async Task DatesStatsAndOnThisDay()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2024-12-02", "Two years ago", 0);
        await Save(u, "2025-12-02", "Last year", 0);
        await Save(u, "2026-12-01", "Yesterday", 0);
        await Save(u, "2026-12-02", "Today", 0);
        var otd = await Json(await u.Client.GetAsync("/api/entries/on-this-day?date=2026-12-02"));
        Assert.Equal(["2025-12-02", "2024-12-02"], otd.EnumerateArray().Select(e => e.GetProperty("date").GetString()));
        var stats = await Json(await u.Client.GetAsync("/api/entries/stats?today=2026-12-02"));
        Assert.Equal(4, stats.GetProperty("entries").GetInt32());
        Assert.Equal(2, stats.GetProperty("streak").GetInt32());
        Assert.Equal(4, (await Json(await u.Client.GetAsync("/api/entries/dates"))).GetArrayLength());
    }

    [Fact]
    public async Task TagsAreUniqueCaseInsensitivelyAndEncrypted()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-04-01", "Tagged day", 0);
        var e = await Json(await u.Client.PutAsJsonAsync("/api/entries/2026-04-01/tags", new { names = new[] { "Family", "#family", " work " } }));
        Assert.Equal(["Family", "work"], e.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        await Save(u, "2026-04-02", "Another", 0);
        await u.Client.PutAsJsonAsync("/api/entries/2026-04-02/tags", new { names = new[] { "FAMILY" } });
        var tags = await Json(await u.Client.GetAsync("/api/tags"));
        Assert.Equal(2, tags.GetArrayLength());
        Assert.Equal(2, tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "Family").GetProperty("count").GetInt32());
        var raw = await app.WithDb(db => db.Tags.Where(t => t.UserId == u.UserId).Select(t => t.NameEncrypted).ToListAsync());
        Assert.All(raw, n => Assert.DoesNotContain("amily", n));
    }

    [Fact]
    public async Task TagsCanBeRenamedMergedAndDeleted()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-04-03", "x", 0);
        await u.Client.PutAsJsonAsync("/api/entries/2026-04-03/tags", new { names = new[] { "runing", "running", "gym" } });
        var tags = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await u.Client.PutAsJsonAsync($"/api/tags/{tags["runing"]}", new { name = "Running" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsJsonAsync($"/api/tags/{tags["runing"]}/merge", new { intoId = tags["running"] })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PutAsJsonAsync($"/api/tags/{tags["gym"]}", new { name = "Gym time" })).StatusCode);
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-04-03"));
        Assert.Equal(["Gym time", "running"], day.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync($"/api/tags/{tags["gym"]}")).StatusCode);
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/tags/{tags["running"]}")).StatusCode);
    }

    [Fact]
    public async Task KeywordSearch()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2026-05-01", "Went running by the **lake** with Sam. It was sunny.", 0);
        await Save(u, "2026-05-02", "Rainy day. Stayed in, read a book about lakes.", 0);
        await Save(u, "2026-05-03", "Café with Zoë.", 0);
        await u.Client.PutAsJsonAsync("/api/entries/2026-05-03/tags", new { names = new[] { "friends" } });

        async Task<List<string?>> Find(string q) =>
            (await Json(await u.Client.GetAsync("/api/search?q=" + Uri.EscapeDataString(q)))).GetProperty("results").EnumerateArray().Select(r => r.GetProperty("date").GetString()).ToList();

        Assert.Equal(["2026-05-02", "2026-05-01"], await Find("lake"));
        Assert.Equal(["2026-05-01"], await Find("lake -rainy"));
        Assert.Equal(["2026-05-01"], await Find("\"with Sam\""));
        Assert.Equal(["2026-05-01"], await Find("run*"));
        Assert.Equal(["2026-05-03"], await Find("cafe zoe"));
        Assert.Equal(["2026-05-03"], await Find("#friends"));
        Assert.Empty(await Find("#nosuchtag"));
        var ranged = await Json(await u.Client.GetAsync("/api/search?q=lake&from=2026-05-02&to=2026-05-31"));
        Assert.Single(ranged.GetProperty("results").EnumerateArray());
        var hit = (await Json(await u.Client.GetAsync("/api/search?q=sunny"))).GetProperty("results")[0];
        var snippet = hit.GetProperty("snippet").GetString()!;
        var h = hit.GetProperty("highlights")[0];
        Assert.Equal("sunny", snippet.Substring(h[0].GetInt32(), h[1].GetInt32()));
    }

    [Fact]
    public async Task SettingsCanBeChanged()
    {
        var u = await app.NewUserAsync();
        var s = await Json(await u.Client.PutAsJsonAsync("/api/settings", new { theme = "dark", fontSize = "large", weekStartsOn = 1 }));
        Assert.Equal("dark", s.GetProperty("theme").GetString());
        Assert.Equal("large", s.GetProperty("fontSize").GetString());
        Assert.Equal("normal", s.GetProperty("pageWidth").GetString());   // the default
        s = await Json(await u.Client.PutAsJsonAsync("/api/settings", new { pageWidth = "wider" }));
        Assert.Equal("wider", s.GetProperty("pageWidth").GetString());
        Assert.Equal("large", s.GetProperty("fontSize").GetString());     // the rest is left alone
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/settings", new { pageWidth = "huge" })).StatusCode);
        Assert.Equal("wider", (await Json(await u.Client.GetAsync("/api/settings"))).GetProperty("pageWidth").GetString());
        Assert.False(s.GetProperty("aiEnabled").GetBoolean());   // AI is off until the user turns it on
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/settings", new { theme = "neon" })).StatusCode);
        var activity = await Json(await u.Client.GetAsync("/api/activity"));
        Assert.Contains(activity.EnumerateArray(), a => a.GetProperty("event").GetString() == "SIGN_IN");
    }
}
