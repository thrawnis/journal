using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>The AI tags with a few broad themes (or the person's own tags), and older tags can be sorted into them.</summary>
[Collection("app")]
public class ThemeTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<JsonElement>(); }

    private static async Task<string> Tags(TestApp.User u, string date) => string.Join(",", (await Json(await u.Client.GetAsync($"/api/entries/{date}")))
        .GetProperty("tags").EnumerateArray().Select(t => $"{t.GetProperty("name").GetString()}:{t.GetProperty("source").GetString()}:{t.GetProperty("kind").GetString()}"));

    private static async Task Save(TestApp.User u, string date, string content, params string[] tags)
    {
        (await u.Client.PutAsJsonAsync($"/api/entries/{date}", new { content, baseVersion = 0 })).EnsureSuccessStatusCode();
        if (tags.Length > 0) (await u.Client.PutAsJsonAsync($"/api/entries/{date}/tags", new { names = tags })).EnsureSuccessStatusCode();
    }

    /// <summary>Marks tags on an entry as added by the AI (as older versions did, with whatever names they came up with).</summary>
    private Task ByAi(TestApp.User u, string date, params string[] tags) => app.WithDb(async db =>
    {
        var d = DateOnly.Parse(date);
        var names = await Json(await u.Client.GetAsync("/api/tags"));
        var ids = names.EnumerateArray().Where(t => tags.Contains(t.GetProperty("name").GetString())).Select(t => t.GetProperty("id").GetInt32()).ToList();
        return await db.EntryTags.Where(t => t.Entry.UserId == u.UserId && t.Entry.EntryDate == d && ids.Contains(t.TagId))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Source, TagSource.Ai));
    });

    [Fact]
    public async Task OnlyThemesAndThePersonsOwnTagsAreUsed()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await Save(u, "2024-05-01", "One.");
        await u.Client.PostAsync("/api/ai/entries/2024-05-01/process", null);
        // "daily life" is made up, so it's dropped; Sam is a person.
        Assert.Equal("family:ai:topic,Sam:ai:person", await Tags(u, "2024-05-01"));

        // Once the person uses a tag, the AI may too.
        await Save(u, "2024-05-02", "Two.", "daily life");
        await Save(u, "2024-05-03", "Three.");
        await u.Client.PostAsync("/api/ai/entries/2024-05-03/process", null);
        Assert.Equal("daily life:ai:topic,family:ai:topic,Sam:ai:person", await Tags(u, "2024-05-03"));
    }

    [Fact]
    public async Task AThemeThatIsAJournalsNameIsNotSuggested()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        (await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "Family", color = "pink" })).EnsureSuccessStatusCode();
        await Save(u, "2024-05-01", "One.");
        await u.Client.PostAsync("/api/ai/entries/2024-05-01/process", null);
        Assert.Equal("Sam:ai:person", await Tags(u, "2024-05-01"));
    }

    [Fact]
    public async Task TidyingSortsOldAiTagsIntoThemesAndLeavesThePersonsAlone()
    {
        var u = await app.NewUserAsync();
        var marker = "never-sent-" + Guid.NewGuid().ToString("N");
        await Save(u, "2024-05-01", marker, "hiking", "trail snacks", "budget meeting", "dentist", "Alex", "odd one", "mine");
        await Save(u, "2024-05-02", "Two.", "sunset", "hiking");
        await Save(u, "2024-05-03", "Three.", "budget meeting", "outdoors");
        await ByAi(u, "2024-05-01", "hiking", "trail snacks", "budget meeting", "dentist", "Alex", "odd one");
        await ByAi(u, "2024-05-02", "sunset", "hiking");
        await ByAi(u, "2024-05-03", "budget meeting");
        var before = await Json(await u.Client.GetAsync("/api/entries/2024-05-01"));

        // Not while AI is off.
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsync("/api/ai/tags/tidy", null)).StatusCode);
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        app.Ai.Clear();
        var r = await Json(await u.Client.PostAsync("/api/ai/tags/tidy", null));
        Assert.Equal(6, r.GetProperty("sorted").GetInt32());
        Assert.Equal(1, r.GetProperty("left").GetInt32());   // "gardening" isn't a theme: "odd one" stays
        Assert.Equal(JsonValueKind.Null, r.GetProperty("next").ValueKind);
        Assert.False(app.Ai.SawText(marker));
        Assert.False(app.Ai.SawText("mine"));

        // "odd one" still counts as one of the two topics, and most of the others were about the outdoors.
        Assert.Equal("Alex:ai:person,mine:user:topic,odd one:ai:topic,outdoors:ai:topic", await Tags(u, "2024-05-01"));
        Assert.Equal("outdoors:ai:topic", await Tags(u, "2024-05-02"));
        Assert.Equal("outdoors:user:topic,work:ai:topic", await Tags(u, "2024-05-03"));
        var names = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.DoesNotContain("hiking", names);
        // The entry itself wasn't changed.
        var after = await Json(await u.Client.GetAsync("/api/entries/2024-05-01"));
        Assert.Equal(before.GetProperty("version").GetInt32(), after.GetProperty("version").GetInt32());
        Assert.Equal(before.GetProperty("updatedAt").GetDateTime(), after.GetProperty("updatedAt").GetDateTime());
    }

    [Fact]
    public async Task TidyingNeverBringsBackARemovedTagAndTouchesOnlyYourOwn()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await Save(u, "2024-05-01", "One.", "outdoors", "hiking");
        await ByAi(u, "2024-05-01", "outdoors", "hiking");
        await u.Client.PutAsJsonAsync("/api/entries/2024-05-01/tags", new { names = new[] { "hiking" } });   // no to "outdoors"
        var other = await app.NewUserAsync();
        await Save(other, "2024-05-01", "Theirs.", "hiking");
        await ByAi(other, "2024-05-01", "hiking");

        await Json(await u.Client.PostAsync("/api/ai/tags/tidy", null));
        Assert.Equal("", await Tags(u, "2024-05-01"));
        Assert.Equal("hiking:ai:topic", await Tags(other, "2024-05-01"));
    }

    [Fact]
    public async Task ManyTagsAreSortedInSteps()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        for (var d = 1; d <= 3; d++)
        {
            var names = Enumerable.Range(0, 20).Select(i => $"t{d}-{i}").ToArray();
            await Save(u, $"2024-06-0{d}", "x", names);
            await ByAi(u, $"2024-06-0{d}", names);
        }
        var first = await Json(await u.Client.PostAsync("/api/ai/tags/tidy", null));
        Assert.Equal(10, first.GetProperty("remaining").GetInt32());
        var second = await Json(await u.Client.PostAsync($"/api/ai/tags/tidy?after={first.GetProperty("next").GetInt32()}", null));
        Assert.Equal(10, second.GetProperty("left").GetInt32());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
    }

    [Fact]
    public async Task AiTagsCanBeRemovedOnTheirOwnEvenWithAiOff()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await Save(u, "2024-05-01", "One.", "mine");
        await u.Client.PostAsync("/api/ai/entries/2024-05-01/process", null);
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = false });
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync("/api/ai/tags")).StatusCode);
        Assert.Equal("mine:user:topic", await Tags(u, "2024-05-01"));
        Assert.Equal("You wrote about your day.", (await Json(await u.Client.GetAsync("/api/entries/2024-05-01"))).GetProperty("summary").GetString());
    }
}
