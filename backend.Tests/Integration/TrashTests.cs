using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Integration;

/// <summary>Deleted entries wait in the Trash for 30 days.</summary>
[Collection("app")]
public class TrashTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<JsonElement> Save(TestApp.User u, string key, string content, int baseVersion = 0) =>
        (await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion }))).GetProperty("entry");

    private static async Task<JsonElement> TrashList(TestApp.User u) => await Json(await u.Client.GetAsync("/api/trash"));

    [Fact]
    public async Task ATrashedEntryIsHiddenEverywhereAndCanBeRestored()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-04-02", "Walked to the lake with Sam.");
        await u.Client.PutAsJsonAsync("/api/entries/2025-04-02/tags", new { names = new[] { "outdoors" } });
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync("/api/entries/2025-04-02")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/2025-04-02")).StatusCode);
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/entries"))).GetProperty("entries").GetArrayLength());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/entries/dates"))).GetArrayLength());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/search?q=lake"))).GetProperty("results").GetArrayLength());
        var tag = (await Json(await u.Client.GetAsync("/api/tags")))[0];
        Assert.Equal(0, tag.GetProperty("count").GetInt32());   // the tag stays, for the restore

        var list = await TrashList(u);
        var item = Assert.Single(list.EnumerateArray());
        Assert.Equal("2025-04-02", item.GetProperty("date").GetString());
        Assert.Equal("Walked to the lake with Sam.", item.GetProperty("preview").GetString());
        Assert.True(item.GetProperty("removedAt").GetDateTime() > DateTime.UtcNow.AddDays(29));
        // Still encrypted at rest.
        Assert.DoesNotContain("lake", await app.WithDb(db => db.Entries.IgnoreQueryFilters().Where(e => e.UserId == u.UserId).Select(e => e.ContentEncrypted).FirstAsync()));

        var r = await Json(await u.Client.PostAsync($"/api/trash/{item.GetProperty("id").GetString()}/restore", null));
        Assert.False(r.GetProperty("merged").GetBoolean());
        var back = await Json(await u.Client.GetAsync("/api/entries/2025-04-02"));
        Assert.Equal("Walked to the lake with Sam.\n", back.GetProperty("content").GetString());
        Assert.Equal("outdoors", back.GetProperty("tags")[0].GetProperty("name").GetString());
        Assert.Equal(0, (await TrashList(u)).GetArrayLength());
    }

    [Fact]
    public async Task RestoringADayWrittenInAgainAddsTheTextBelowAndKeepsAnEarlierVersion()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-04-03", "Old words.");
        await u.Client.PutAsJsonAsync("/api/entries/2025-04-03/tags", new { names = new[] { "old" } });
        await u.Client.DeleteAsync("/api/entries/2025-04-03");
        await Save(u, "2025-04-03", "New words.");
        var id = (await TrashList(u))[0].GetProperty("id").GetString();

        var r = await Json(await u.Client.PostAsync($"/api/trash/{id}/restore", null));
        Assert.True(r.GetProperty("merged").GetBoolean());
        var day = await Json(await u.Client.GetAsync("/api/entries/2025-04-03"));
        Assert.Equal("New words.\n\nOld words.\n", day.GetProperty("content").GetString());
        Assert.Equal("old", day.GetProperty("tags")[0].GetProperty("name").GetString());
        var revisions = await Json(await u.Client.GetAsync("/api/entries/2025-04-03/revisions"));
        Assert.Contains(revisions.EnumerateArray(), v => v.GetProperty("preview").GetString() == "New words.");
        Assert.Equal(0, (await TrashList(u)).GetArrayLength());
    }

    [Fact]
    public async Task MonthEntriesGoToTheTrashToo()
    {
        var u = await app.NewUserAsync();
        var e = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2019-06", title = "Moving house", content = "Boxes." }));
        var id = e.GetProperty("id").GetString();
        await u.Client.DeleteAsync($"/api/entries/{id}");
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/entries/periods"))).GetArrayLength());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/entries/period-dates"))).GetArrayLength());
        var item = (await TrashList(u))[0];
        Assert.Equal("month", item.GetProperty("precision").GetString());
        Assert.Equal("Moving house", item.GetProperty("title").GetString());
        await u.Client.PostAsync($"/api/trash/{id}/restore", null);
        Assert.Equal("Moving house", (await Json(await u.Client.GetAsync($"/api/entries/{id}"))).GetProperty("title").GetString());
    }

    [Fact]
    public async Task DeletingForeverAndEmptyingTheTrashRemoveEntriesAndUnusedTags()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-01-01", "One.");
        await Save(u, "2025-01-02", "Two.");
        await Save(u, "2025-01-03", "Three.");
        await u.Client.PutAsJsonAsync("/api/entries/2025-01-01/tags", new { names = new[] { "gone" } });
        foreach (var d in new[] { "2025-01-01", "2025-01-02", "2025-01-03" }) await u.Client.DeleteAsync($"/api/entries/{d}");
        var ids = (await TrashList(u)).EnumerateArray().ToDictionary(x => x.GetProperty("date").GetString()!, x => x.GetProperty("id").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync($"/api/trash/{ids["2025-01-01"]}")).StatusCode);
        Assert.Equal(2, (await TrashList(u)).GetArrayLength());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/tags"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.PostAsync($"/api/trash/{ids["2025-01-01"]}/restore", null)).StatusCode);

        Assert.Equal(2, (await Json(await u.Client.DeleteAsync("/api/trash"))).GetProperty("deleted").GetInt32());
        Assert.Equal(0, (await TrashList(u)).GetArrayLength());
        Assert.Equal(0, await app.WithDb(db => db.Entries.IgnoreQueryFilters().CountAsync(e => e.UserId == u.UserId)));
    }

    [Fact]
    public async Task OtherPeopleCantSeeRestoreOrDeleteYourTrash()
    {
        var owner = await app.NewUserAsync();
        var other = await app.NewUserAsync();
        await Save(owner, "2025-02-02", "Mine.");
        await owner.Client.DeleteAsync("/api/entries/2025-02-02");
        var id = (await TrashList(owner))[0].GetProperty("id").GetString();

        Assert.Equal(0, (await TrashList(other)).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsync($"/api/trash/{id}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/trash/{id}")).StatusCode);
        Assert.Equal(0, (await Json(await other.Client.DeleteAsync("/api/trash"))).GetProperty("deleted").GetInt32());
        Assert.Equal(1, (await TrashList(owner)).GetArrayLength());
    }

    [Fact]
    public async Task EntriesAreRemovedForGoodAfterThirtyDays()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-03-01", "Old.");
        await Save(u, "2025-03-02", "Recent.");
        await u.Client.PutAsJsonAsync("/api/entries/2025-03-01/tags", new { names = new[] { "purged" } });
        await u.Client.DeleteAsync("/api/entries/2025-03-01");
        await u.Client.DeleteAsync("/api/entries/2025-03-02");
        await app.WithDb(db => db.Entries.IgnoreQueryFilters().Where(e => e.UserId == u.UserId && e.EntryDate == new DateOnly(2025, 3, 1))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DeletedAt, DateTime.UtcNow.AddDays(-31))));

        await app.WithDb(db => Trash.PurgeAsync(db, DateTime.UtcNow));
        var left = Assert.Single((await TrashList(u)).EnumerateArray());
        Assert.Equal("2025-03-02", left.GetProperty("date").GetString());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/tags"))).GetArrayLength());
    }

    [Fact]
    public async Task ADayCanBeWrittenAgainWhileItsOldTextIsInTheTrash()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-05-05", "First.");
        await u.Client.DeleteAsync("/api/entries/2025-05-05");
        await Save(u, "2025-05-05", "Second.");
        await u.Client.DeleteAsync("/api/entries/2025-05-05");
        Assert.Equal(2, (await TrashList(u)).GetArrayLength());
        // Restoring both: the first comes back as the day, the second is added to it.
        foreach (var x in (await TrashList(u)).EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToList())
            Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync($"/api/trash/{x}/restore", null)).StatusCode);
        var content = (await Json(await u.Client.GetAsync("/api/entries/2025-05-05"))).GetProperty("content").GetString();
        Assert.Contains("First.", content);
        Assert.Contains("Second.", content);
    }
}
