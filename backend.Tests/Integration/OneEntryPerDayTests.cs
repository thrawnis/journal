using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>A day has one entry: whatever would make a second is added to it, under its journals' hashtags, and nothing is lost.</summary>
[Collection("app")]
public class OneEntryPerDayTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync()); return await r.Content.ReadFromJsonAsync<JsonElement>(); }
    private static async Task<int> NewJournal(TestApp.User u, string name) =>
        (await Json(await u.Client.PostAsJsonAsync("/api/tags/journals", new { name }))).GetProperty("id").GetInt32();
    private static async Task<string> Save(TestApp.User u, string key, string content, int v = 0) =>
        (await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion = v }))).GetProperty("entry").GetProperty("id").GetString()!;
    private static async Task Tag(TestApp.User u, string key, params string[] names) => await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}/tags", new { names }));
    private static async Task<List<JsonElement>> Day(TestApp.User u, string date) => (await Json(await u.Client.GetAsync($"/api/entries/day/{date}"))).EnumerateArray().ToList();
    private static string Text(JsonElement e) => e.GetProperty("content").GetString()!;
    private static string Tags(JsonElement e) => string.Join(",", e.GetProperty("tags").EnumerateArray().Select(t => $"{t.GetProperty("name").GetString()}:{t.GetProperty("source").GetString()}"));
    private static async Task Photo(TestApp.User u, string key, byte n)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(PhotoTests.Jpeg(40, 30, n)), "image", "p.jpg" }, { new ByteArrayContent(PhotoTests.Jpeg(8, 6, n)), "thumb", "t.jpg" }, { new StringContent("40"), "width" }, { new StringContent("30"), "height" } };
        await Json(await u.Client.PostAsync($"/api/entries/{key}/photos", form));
    }
    private static async Task<JsonElement> Import(TestApp.User u, object entries, bool preview = false, string conflict = "separate")
    {
        var json = JsonSerializer.Serialize(new { format = "journal-export", version = 1, entries });
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(json)), "file", "j.json" }, { new StringContent(preview ? "true" : "false"), "preview" }, { new StringContent(conflict), "conflict" } };
        return await Json(await u.Client.PostAsync("/api/import", form));
    }
    private static string Actions(JsonElement r) => string.Join(",", r.GetProperty("days").EnumerateArray().Select(d => d.GetProperty("action").GetString()));

    [Fact]
    public async Task ASecondEntryForADayIsRefusedWithTheOneThere()
    {
        var u = await app.NewUserAsync();
        var id = await Save(u, "2025-03-01", "Morning.");
        var r = await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03-01" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("day_taken", body.GetProperty("code").GetString());
        Assert.Equal(id, body.GetProperty("entry").GetProperty("id").GetString());
        Assert.Single(await Day(u, "2025-03-01"));
        // Ranges, months and years can still have several.
        for (var i = 0; i < 2; i++) await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03" }));

        // A blank day's entry can start in a journal; only the person's own.
        var work = await NewJournal(u, "Work");
        var started = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03-02", journal = work }));
        Assert.Equal(("Work:section", "#Work\n"), (Tags(started), Text(started)));
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03-02", journal = work })).StatusCode);
    }

    [Fact]
    public async Task MovingToATakenDayAsksThenMakesItPartOfThatEntry()
    {
        var u = await app.NewUserAsync();
        await NewJournal(u, "Work");
        await NewJournal(u, "Family");
        var there = await Save(u, "2025-03-01", "Woke early.\n\n#Work\n\nBudget.\n\n#Family\n\nDinner.");
        await Photo(u, there, 1);
        var moving = await Save(u, "2025-03-02", "Meeting.");
        await Save(u, moving, "Long meeting.", 1);
        await Save(u, moving, "Call.", 2);   // (a big deletion: the text before is kept)
        await Tag(u, moving, "Work", "money");
        await Json(await u.Client.PutAsJsonAsync($"/api/entries/{moving}/star", new { starred = true }));
        await Photo(u, moving, 1);
        await Photo(u, moving, 2);
        var before = (await Json(await u.Client.GetAsync($"/api/entries/{moving}/revisions"))).GetArrayLength();
        Assert.True(before > 0);

        var no = await u.Client.PutAsJsonAsync($"/api/entries/{moving}/period", new { period = "2025-03-01" });
        Assert.Equal(HttpStatusCode.Conflict, no.StatusCode);
        Assert.Equal("#Work\n\nCall.\n", Text(Assert.Single(await Day(u, "2025-03-02"))));

        // Someone else can't do it.
        var other = await app.NewUserAsync();
        await Save(other, "2025-03-01", "Theirs.");
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/entries/{moving}/period", new { period = "2025-03-01", combine = true })).StatusCode);

        var one = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{moving}/period", new { period = "2025-03-01", combine = true }));
        Assert.Equal(there, one.GetProperty("id").GetString());
        Assert.Equal("Woke early.\n\n#Work\n\nBudget.\n\nCall.\n\n#Family\n\nDinner.\n", Text(one));
        Assert.Equal("Family:section,Work:section,money:user", Tags(one));
        Assert.True(one.GetProperty("starred").GetBoolean());
        Assert.Equal(2, one.GetProperty("photos").GetArrayLength());   // the same photo twice is one
        Assert.Empty(await Day(u, "2025-03-02"));
        Assert.Single(await Day(u, "2025-03-01"));
        // Both entries' earlier versions are kept, and the text from before this.
        Assert.Equal(before + 1, (await Json(await u.Client.GetAsync($"/api/entries/{there}/revisions"))).GetArrayLength());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/trash"))).GetArrayLength());
    }

    [Fact]
    public async Task OtherWritingJoinsAnEntryWithoutChangingItsJournals()
    {
        var u = await app.NewUserAsync();
        await NewJournal(u, "Work");
        await Save(u, "2025-03-01", "Budget.");
        await Tag(u, "2025-03-01", "Work");
        var b = await Save(u, "2025-03-02", "Sunny.");
        var one = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{b}/period", new { period = "2025-03-01", combine = true }));
        Assert.Equal("Sunny.\n\n#Work\n\nBudget.\n", Text(one));
        Assert.Equal("Work:section", Tags(one));
        // More of the same journal's goes under the same hashtag.
        await Save(u, "2025-04-01", "Budget.");
        await Tag(u, "2025-04-01", "Work");
        var c = await Save(u, "2025-04-02", "Call.");
        await Tag(u, c, "Work");
        one = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{c}/period", new { period = "2025-04-01", combine = true }));
        Assert.Equal("#Work\n\nBudget.\n\nCall.\n", Text(one));
        Assert.Equal("Work:section", Tags(one));
    }

    [Fact]
    public async Task PrivateJournalsStayApartAndGiveNothingAway()
    {
        var u = await app.NewUserAsync();
        var secret = await NewJournal(u, "Secret");
        await Save(u, "2025-03-01", "Hidden thoughts.");
        await Tag(u, "2025-03-01", "Secret");
        await Json(await u.Client.PutAsJsonAsync($"/api/journals/{secret}/private", new { @private = true }));
        // The day looks blank, and can be written in; the hidden entry isn't touched or hinted at.
        Assert.Empty(await Day(u, "2025-03-01"));
        await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03-01", content = "Open." }));
        Assert.Equal(HttpStatusCode.Conflict, (await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-03-01", journal = secret })).StatusCode);
        // An import for the day joins the open entry, never the private one.
        await Import(u, new[] { new { date = "2025-03-01", content = "Imported." } });
        Assert.Equal("Open.\n\nImported.\n", Text(Assert.Single(await Day(u, "2025-03-01"))));
        Assert.Equal(2, await app.WithDb(db => db.Entries.CountAsync(e => e.UserId == u.UserId)));
    }

    [Fact]
    public async Task ImportsAddToADaysEntryOnce()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-03-01", "Morning.");
        var file = new object[]
        {
            new { date = "2025-03-01", content = "Budget.", journals = new[] { new { name = "Work", color = "green" } } },
            new { date = "2025-03-01", content = "Dinner.", journals = new[] { new { name = "Family", color = "pink" } } },
            new { date = "2025-03-02", content = "One." },
            new { date = "2025-03-02", content = "Two." },
        };
        Assert.Equal("append,append,create,append", Actions(await Import(u, file, preview: true)));
        Assert.Equal("append,append,create,append", Actions(await Import(u, file)));
        var one = Assert.Single(await Day(u, "2025-03-01"));
        Assert.Equal("Morning.\n\n#Work\n\nBudget.\n\n#Family\n\nDinner.\n", Text(one));
        Assert.Equal("Family:section,Work:section", Tags(one));
        Assert.Equal("One.\n\nTwo.\n", Text(Assert.Single(await Day(u, "2025-03-02"))));
        // Again: it's all there already, and the journals still have only their parts.
        Assert.Equal("unchanged,unchanged,unchanged,unchanged", Actions(await Import(u, file)));
        Assert.Equal("Family:section,Work:section", Tags(Assert.Single(await Day(u, "2025-03-01"))));

        // Skipping or replacing is about what was in the journal; a file's own entries for a day are both kept.
        var more = new[] { new { date = "2025-03-02", content = "Three." }, new { date = "2025-03-02", content = "Four." } };
        Assert.Equal("skip,skip", Actions(await Import(u, more, conflict: "skip")));
        Assert.Equal("replace,append", Actions(await Import(u, more, conflict: "replace")));
        Assert.Equal("Three.\n\nFour.\n", Text(Assert.Single(await Day(u, "2025-03-02"))));
    }
}
