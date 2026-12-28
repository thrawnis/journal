using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Services;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Journal hashtags in entries, and combining a day's entries into one.</summary>
[Collection("app")]
public class SectionTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync()); return await r.Content.ReadFromJsonAsync<JsonElement>(); }
    private static async Task<int> NewJournal(TestApp.User u, string name) =>
        (await Json(await u.Client.PostAsJsonAsync("/api/tags/journals", new { name }))).GetProperty("id").GetInt32();
    private static async Task<JsonElement> Save(TestApp.User u, string key, string content, int v = 0) =>
        (await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion = v })));
    private async Task<string> Create(TestApp.User u, string date, string content, params string[] tags)
    {
        var id = await app.ExtraEntryAsync(u, date);
        if (content.Length > 0) await Save(u, id, content, 1);
        if (tags.Length > 0) await SetTags(u, id, tags);
        return id;
    }
    private static async Task<JsonElement> SetTags(TestApp.User u, string key, params string[] names) =>
        await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}/tags", new { names }));
    private static async Task<JsonElement> Get(TestApp.User u, string key) => await Json(await u.Client.GetAsync($"/api/entries/{key}"));
    private static string Tags(JsonElement e) => string.Join(",", e.GetProperty("tags").EnumerateArray().Select(t => $"{t.GetProperty("name").GetString()}:{t.GetProperty("source").GetString()}"));
    private static async Task<List<JsonElement>> Day(TestApp.User u, string date) => (await Json(await u.Client.GetAsync($"/api/entries/day/{date}"))).EnumerateArray().ToList();
    private static async Task<List<JsonElement>> Preview(TestApp.User u) => (await Json(await u.Client.GetAsync("/api/journals/combine"))).GetProperty("days").EnumerateArray().ToList();
    private static object Ask(JsonElement d) => new { date = d.GetProperty("date").GetString(), entries = d.GetProperty("entries").EnumerateArray().Select(e => new { id = e.GetProperty("id").GetString(), version = e.GetProperty("version").GetInt32() }) };

    [Fact]
    public async Task HashtagsFileTheEntryAndFollowTheText()
    {
        var u = await app.NewUserAsync();
        var work = await NewJournal(u, "Work");
        await NewJournal(u, "Family");
        await Save(u, "2026-03-01", "Up early.\n\n#work\n\nBudget.\n\n#Family\n\nDinner.\n\n#Unknown\n\nx");
        var e = await Get(u, "2026-03-01");
        Assert.Equal("Family:section,Work:section", Tags(e));
        var feed = await Json(await u.Client.GetAsync($"/api/entries?tags={work}"));
        Assert.Single(feed.GetProperty("entries").EnumerateArray());

        // Hashtags are the only way in or out: leaving a journal out of the tags changes nothing.
        Assert.Equal("Family:section,Work:section", Tags(await SetTags(u, "2026-03-01")));
        // The hashtag goes, and so does the journal.
        await Save(u, "2026-03-01", "Up early.\n\n#Family\n\nDinner.", e.GetProperty("version").GetInt32());
        Assert.Equal("Family:section", Tags(await Get(u, "2026-03-01")));
        // A journal made later picks up the hashtags already written.
        await Save(u, "2026-03-02", "#Travel\n\nPacking.");
        Assert.Equal("", Tags(await Get(u, "2026-03-02")));
        await NewJournal(u, "Travel");
        Assert.Equal("Travel:section", Tags(await Get(u, "2026-03-02")));
    }

    [Fact]
    public async Task RenamingMergingAndRemovingAJournalKeepsHashtagsRight()
    {
        var u = await app.NewUserAsync();
        var work = await NewJournal(u, "Work");
        var job = await NewJournal(u, "Job");
        await Save(u, "2026-03-01", "#Work\n\nBudget for #Work.");
        await Json(await u.Client.PutAsJsonAsync($"/api/tags/{work}", new { name = "Office" }));
        var e = await Get(u, "2026-03-01");
        Assert.Equal("#Office\n\nBudget for #Work.\n", e.GetProperty("content").GetString());
        Assert.Equal(2, e.GetProperty("version").GetInt32());
        Assert.Equal("Office:section", Tags(e));

        // A private journal can only hide whole entries: one only partly in it is in the way.
        await Save(u, "2026-03-05", "Morning.\n\n#Office\n\nCalls.");
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/journals/{work}/private", new { @private = true })).StatusCode);

        (await u.Client.PostAsJsonAsync($"/api/tags/{work}/merge", new { intoId = job })).EnsureSuccessStatusCode();
        e = await Get(u, "2026-03-01");
        Assert.StartsWith("#Job\n", e.GetProperty("content").GetString());
        Assert.Equal("Job:section", Tags(e));
        await Json(await u.Client.PutAsJsonAsync($"/api/tags/{job}/kind", new { kind = "topic" }));
        Assert.Equal("Job:user", Tags(await Get(u, "2026-03-01")));
        await NewJournal(u, "Job");
        (await u.Client.DeleteAsync($"/api/tags/{job}")).EnsureSuccessStatusCode();
        Assert.Equal("", Tags(await Get(u, "2026-03-01")));
    }

    [Fact]
    public async Task NamingAJournalAsATagWritesItsHashtag()
    {
        var u = await app.NewUserAsync();
        await NewJournal(u, "Work");
        await NewJournal(u, "Family");
        await Save(u, "2026-03-01", "Budget.");
        var e = await SetTags(u, "2026-03-01", "Work", "money");
        Assert.Equal(("#Work\n\nBudget.\n", "Work:section,money:user", 2), (e.GetProperty("content").GetString(), Tags(e), e.GetProperty("version").GetInt32()));
        e = await SetTags(u, "2026-03-01", "Work", "Family");
        Assert.Equal(("#Work\n\nBudget.\n\n#Family\n", "Family:section,Work:section"), (e.GetProperty("content").GetString(), Tags(e)));
        // The text from before is kept.
        Assert.Equal(2, (await Json(await u.Client.GetAsync("/api/entries/2026-03-01/revisions"))).GetArrayLength());
        // Not a name that couldn't be written as a hashtag.
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "C #1" })).StatusCode);
    }

    [Fact]
    public async Task EntriesFiledByTickingGetTheirHashtagsAtStartup()
    {
        var u = await app.NewUserAsync();
        var work = await NewJournal(u, "Work");
        var family = await NewJournal(u, "Family");
        var diary = await NewJournal(u, "Diary");
        await Json(await u.Client.PutAsJsonAsync("/api/journals/default", new { id = work }));
        await Json(await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true }));
        async Task Tick(string key, params int[] ids)
        {
            var id = Guid.Parse((await Get(u, key)).GetProperty("id").GetString()!);
            await app.WithDb(async db =>
            {
                foreach (var j in ids)
                    if (await db.EntryTags.FirstOrDefaultAsync(t => t.EntryId == id && t.TagId == j) is { } there) there.Source = Journal.Models.TagSource.User;
                    else db.EntryTags.Add(new Journal.Models.EntryTag { EntryId = id, TagId = j, Source = Journal.Models.TagSource.User });
                return await db.SaveChangesAsync();
            });
        }
        await Save(u, "2026-03-01", "Budget.\n\n#Family\n\nDinner."); await Tick("2026-03-01", work, family);
        await Save(u, "2026-03-02", "Hidden."); await Tick("2026-03-02", diary);
        await SetTags(u, "2026-03-03", "beach"); await Tick("2026-03-03", work);
        await Save(u, "2026-03-04", "Trashed."); await Tick("2026-03-04", work);
        await u.Client.DeleteAsync("/api/entries/2026-03-04");

        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        await JournalHashtagUpgrade.RunAsync(app.Services, log);
        await JournalHashtagUpgrade.RunAsync(app.Services, log);   // once is enough

        var e = await Get(u, "2026-03-01");
        Assert.Equal(("#Family #Work\n\nBudget.\n\n#Family\n\nDinner.\n", "Family:section,Work:section", 2), (e.GetProperty("content").GetString(), Tags(e), e.GetProperty("version").GetInt32()));
        var before = Assert.Single((await Json(await u.Client.GetAsync("/api/entries/2026-03-01/revisions"))).EnumerateArray());
        Assert.Equal("hashtags", before.GetProperty("reason").GetString());
        // A blank day only in the default journal stays blank; private journals stay ticked; the Trash is done too.
        Assert.Equal(("", "beach:user"), ((await Get(u, "2026-03-03")).GetProperty("content").GetString(), Tags(await Get(u, "2026-03-03"))));
        Assert.Equal(1, await app.WithDb(db => db.EntryTags.IgnoreQueryFilters().CountAsync(t => t.TagId == diary && t.Source == Journal.Models.TagSource.User)));
        var trashed = Assert.Single((await Json(await u.Client.GetAsync("/api/trash"))).EnumerateArray());
        Assert.Equal("Trashed.", trashed.GetProperty("preview").GetString());
        (await u.Client.PostAsync($"/api/trash/{trashed.GetProperty("id").GetString()}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal("#Work\n\nTrashed.\n", (await Get(u, "2026-03-04")).GetProperty("content").GetString());
    }

    [Fact]
    public async Task APrivateJournalTakesItsHashtagsOutAndGivesThemBack()
    {
        var u = await app.NewUserAsync();
        var diary = await NewJournal(u, "Diary");
        await NewJournal(u, "Work");
        await Save(u, "2026-03-01", "#Diary\n\nThoughts.");
        await Save(u, "2026-03-02", "#Work #Diary\n\nQuitting?");
        await Json(await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true }));
        Assert.Empty(await Day(u, "2026-03-01"));
        Assert.Empty(await Day(u, "2026-03-02"));
        (await u.Client.PostAsJsonAsync("/api/journals/private/show", new { reauthToken = await TestApp.ReauthAsync(u) })).EnsureSuccessStatusCode();
        Assert.Equal(("Thoughts.\n", "Diary:user"), ((await Day(u, "2026-03-01"))[0].GetProperty("content").GetString(), Tags((await Day(u, "2026-03-01"))[0])));
        Assert.Equal(("#Work\n\nQuitting?\n", "Diary:user,Work:section"), ((await Day(u, "2026-03-02"))[0].GetProperty("content").GetString(), Tags((await Day(u, "2026-03-02"))[0])));
        await Json(await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = false }));
        Assert.Equal(("#Diary\n\nThoughts.\n", "Diary:section"), ((await Get(u, "2026-03-01")).GetProperty("content").GetString(), Tags(await Get(u, "2026-03-01"))));
        Assert.Equal("Diary:section,Work:section", Tags(await Get(u, "2026-03-02")));
    }

    [Theory]
    [InlineData("json")]
    [InlineData("md")]
    [InlineData("zip")]
    [InlineData("docx")]
    [InlineData("txt")]
    public async Task HashtagsGoThroughEveryExportAndComeBack(string format)
    {
        var u = await app.NewUserAsync();
        await NewJournal(u, "Work");
        await NewJournal(u, "Road Trips");
        await Save(u, "2026-03-01", "#Work\n\nBudget.\n\n#Road Trips\n\nDrive.");
        await Save(u, "2026-03-02", "Intro.\n\n#Work\n\nMore.");
        var file = await (await u.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
        var fresh = await app.NewUserAsync();
        var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", $"journal.{format}" }, { new StringContent("false"), "preview" }, { new StringContent("append"), "conflict" } };
        await Json(await fresh.Client.PostAsync("/api/import", form));
        Assert.Equal("Road Trips:section,Work:section", Tags(await Get(fresh, "2026-03-01")));
        var second = await Get(fresh, "2026-03-02");
        Assert.Equal("Work:section", Tags(second));
        Assert.Contains("Intro.", second.GetProperty("content").GetString());
    }

    [Fact]
    public async Task CombiningMakesOneEntryAndCanBeUndone()
    {
        var u = await app.NewUserAsync();
        foreach (var j in new[] { "Work", "Family", "Secret" }) await NewJournal(u, j);
        var a = await Create(u, "2026-03-01", "Budget.", "Work", "money");
        var b = await Create(u, "2026-03-01", "Dinner.", "Family", "food");
        var c = await Create(u, "2026-03-01", "Woke early.");
        await u.Client.PutAsJsonAsync($"/api/entries/{b}/star", new { starred = true });
        await Create(u, "2026-03-02", "Only one.", "Work");
        await Create(u, "2026-03-03", "Hidden.", "Secret");
        await Create(u, "2026-03-03", "Seen.");
        var secret = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().First(t => t.GetProperty("name").GetString() == "Secret").GetProperty("id").GetInt32();
        await Json(await u.Client.PutAsJsonAsync($"/api/journals/{secret}/private", new { @private = true }));

        // Shown first, changing nothing; a day whose other entry is in a private journal isn't offered.
        var day = Assert.Single(await Preview(u));
        Assert.Equal("2026-03-01", day.GetProperty("date").GetString());
        Assert.Equal("Woke early.\n\n#Work\n\nBudget.\n\n#Family\n\nDinner.\n", day.GetProperty("content").GetString());
        Assert.Equal(3, (await Day(u, "2026-03-01")).Count);

        // Changed since it was shown: left alone.
        await Save(u, c, "Woke very early.", 2);
        var no = await Json(await u.Client.PostAsJsonAsync("/api/journals/combine", new { days = new[] { Ask(day) } }));
        Assert.Empty(no.GetProperty("combined").EnumerateArray());
        Assert.Single(no.GetProperty("skipped").EnumerateArray());
        Assert.Equal(3, (await Day(u, "2026-03-01")).Count);

        // Nobody else's entries.
        var other = await app.NewUserAsync();
        var day2 = Assert.Single(await Preview(u));
        Assert.Empty((await Json(await other.Client.PostAsJsonAsync("/api/journals/combine", new { days = new[] { Ask(day2) } }))).GetProperty("combined").EnumerateArray());

        var done = await Json(await u.Client.PostAsJsonAsync("/api/journals/combine", new { days = new[] { Ask(day2) } }));
        var made = Assert.Single(done.GetProperty("combined").EnumerateArray());
        var one = Assert.Single(await Day(u, "2026-03-01"));
        Assert.StartsWith("Woke very early.\n\n#Work", one.GetProperty("content").GetString());
        Assert.Equal("Family:section,Work:section,food:user,money:user", Tags(one));
        Assert.True(one.GetProperty("starred").GetBoolean());
        Assert.Equal(3, (await Json(await u.Client.GetAsync("/api/trash"))).GetArrayLength());
        Assert.Empty(await Preview(u));

        // Undo: the three are back as they were, the combined one is in the Trash. Not for anyone else.
        var undo = new { days = new[] { made } };
        Assert.Equal(0, (await Json(await other.Client.PostAsJsonAsync("/api/journals/combine/undo", undo))).GetProperty("undone").GetInt32());
        Assert.Equal(1, (await Json(await u.Client.PostAsJsonAsync("/api/journals/combine/undo", undo))).GetProperty("undone").GetInt32());
        Assert.Equal(new[] { a, b, c }, (await Day(u, "2026-03-01")).Select(e => e.GetProperty("id").GetString()));
        Assert.Equal(1, (await Json(await u.Client.GetAsync("/api/trash"))).GetArrayLength());
    }

    [Fact]
    public async Task CombiningBringsThePhotosAndVoiceNotes()
    {
        var u = await app.NewUserAsync();
        await NewJournal(u, "Work");
        var a = await Create(u, "2026-03-01", "Budget.", "Work");
        var b = await Create(u, "2026-03-01", "Plain.");
        var webm = VoiceNoteTests.Webm();
        foreach (var (id, n) in new[] { (a, (byte)1), (b, (byte)2) })
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent(PhotoTests.Jpeg(40, 30, n)), "image", "p.jpg" }, { new ByteArrayContent(PhotoTests.Jpeg(8, 6, n)), "thumb", "t.jpg" }, { new StringContent("40"), "width" }, { new StringContent("30"), "height" } };
            await Json(await u.Client.PostAsync($"/api/entries/{id}/photos", form));
        }
        await Json(await VoiceNoteTests.AddAsync(u, a, webm));
        var day = Assert.Single(await Preview(u));
        Assert.Equal((2, 1), (day.GetProperty("photos").GetInt32(), day.GetProperty("voiceNotes").GetInt32()));
        await Json(await u.Client.PostAsJsonAsync("/api/journals/combine", new { days = new[] { Ask(day) } }));
        (await u.Client.DeleteAsync("/api/trash")).EnsureSuccessStatusCode();   // the copies don't depend on the originals
        var one = Assert.Single(await Day(u, "2026-03-01"));
        var photos = one.GetProperty("photos").EnumerateArray().ToList();
        Assert.Equal(2, photos.Count);
        Assert.Equal(PhotoTests.Jpeg(40, 30, 1), await (await u.Client.GetAsync($"/api/photos/{photos[0].GetProperty("id").GetString()}")).Content.ReadAsByteArrayAsync());
        var note = Assert.Single(one.GetProperty("voiceNotes").EnumerateArray());
        Assert.Equal(webm, await (await u.Client.GetAsync($"/api/voice/{note.GetProperty("id").GetString()}")).Content.ReadAsByteArrayAsync());
    }
}
