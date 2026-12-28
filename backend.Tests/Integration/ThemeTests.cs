using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Models;
using Journal.Services.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Integration;

/// <summary>The AI tags with a few broad themes (or the person's own tags), and its tags can be cleared and made again.</summary>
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

    private async Task RunBackgroundAsync()
    {
        await app.WithDb(db => db.Entries.Where(e => e.UpdatedAt > DateTime.UtcNow.AddMinutes(-5)).ExecuteUpdateAsync(s => s.SetProperty(e => e.UpdatedAt, DateTime.UtcNow.AddMinutes(-10))));
        var svc = new AiBackgroundService(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Ai,
            app.Services.GetRequiredService<Journal.Services.BusyTracker>(), app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AiBackgroundService>>());
        while (await svc.RunOnceAsync(CancellationToken.None)) { }
    }

    [Fact]
    public async Task RedoingClearsTheAisTagsAndMakesThemAgainWithoutTouchingAnythingElse()
    {
        var u = await app.NewUserAsync();
        var other = await app.NewUserAsync();
        foreach (var x in new[] { u, other })
        {
            await Save(x, "2024-05-01", "One.", "hiking", "trail snacks", "mine");
            await x.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        }
        await RunBackgroundAsync();
        foreach (var x in new[] { u, other }) await ByAi(x, "2024-05-01", "hiking", "trail snacks");
        // A tag from an import, and a journal that began as an AI tag.
        await Save(u, "2024-05-02", "Two.", "from file", "Travels");
        await RunBackgroundAsync();
        await ByAi(u, "2024-05-02", "Travels");
        var tags = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("id").GetInt32());
        await app.WithDb(db => db.EntryTags.Where(t => t.TagId == tags["from file"]).ExecuteUpdateAsync(s => s.SetProperty(t => t.Source, TagSource.Import)));
        (await u.Client.PutAsJsonAsync($"/api/tags/{tags["Travels"]}/kind", new { kind = "journal" })).EnsureSuccessStatusCode();
        // A summary that isn't the one the AI would write now, to see that it stays.
        var before = await app.WithDb(db => db.EntryAiData.AsNoTracking().Where(a => a.UserId == u.UserId).ToDictionaryAsync(a => a.EntryId));

        app.Ai.Clear();
        Assert.Equal(2, (await Json(await u.Client.PostAsJsonAsync("/api/ai/tags/redo", new { }))).GetProperty("queued").GetInt32());
        // Cleared at once...
        Assert.Equal("mine:user:topic", await Tags(u, "2024-05-01"));
        Assert.Equal("Travels:section:journal,from file:import:topic", await Tags(u, "2024-05-02"));
        var status = await Json(await u.Client.GetAsync("/api/ai/status"));
        Assert.Equal(2, status.GetProperty("retagging").GetInt32());
        Assert.Equal(1, status.GetProperty("importedTags").GetInt32());
        Assert.Equal("You wrote about your day.", (await Json(await u.Client.GetAsync("/api/entries/2024-05-01"))).GetProperty("summary").GetString());

        // ...and made again in the background.
        await RunBackgroundAsync();
        Assert.Equal("family:ai:topic,mine:user:topic,Sam:ai:person", await Tags(u, "2024-05-01"));
        Assert.Equal("Travels:section:journal,family:ai:topic,from file:import:topic,Sam:ai:person", await Tags(u, "2024-05-02"));
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/ai/status"))).GetProperty("retagging").GetInt32());
        Assert.False(app.Ai.SawText("The summary is"));   // only tags were asked for
        foreach (var a in await app.WithDb(db => db.EntryAiData.AsNoTracking().Where(a => a.UserId == u.UserId).ToListAsync()))
        {
            Assert.Equal(before[a.EntryId].SummaryEncrypted, a.SummaryEncrypted);
            Assert.Equal(before[a.EntryId].EmbeddingEncrypted, a.EmbeddingEncrypted);
        }
        // Another person's tags are as they were.
        Assert.Contains("hiking:ai:topic", await Tags(other, "2024-05-01"));

        // Imported tags go only when asked.
        await Json(await u.Client.PostAsJsonAsync("/api/ai/tags/redo", new { imported = true }));
        Assert.Equal("Travels:section:journal", await Tags(u, "2024-05-02"));
    }

    [Fact]
    public async Task ARedoThatFailsIsTriedAgainAndKeepsTheSummary()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2024-05-01", "One.");
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await RunBackgroundAsync();
        await Json(await u.Client.PostAsJsonAsync("/api/ai/tags/redo", new { }));
        app.Ai.FailSummaries = "The AI is down.";
        try { await RunBackgroundAsync(); } finally { app.Ai.FailSummaries = null; }
        Assert.Equal("", await Tags(u, "2024-05-01"));
        Assert.Equal("You wrote about your day.", (await Json(await u.Client.GetAsync("/api/entries/2024-05-01"))).GetProperty("summary").GetString());
        await Json(await u.Client.PostAsync("/api/ai/retry", null));
        await RunBackgroundAsync();
        Assert.Equal("family:ai:topic,Sam:ai:person", await Tags(u, "2024-05-01"));
    }

    [Fact]
    public async Task RedoingRemembersWhatThePersonSaidIsntAPerson()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2024-05-01", "One.");
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await RunBackgroundAsync();
        var sam = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().First(t => t.GetProperty("name").GetString() == "Sam").GetProperty("id").GetInt32();
        (await u.Client.PutAsJsonAsync($"/api/tags/{sam}/kind", new { kind = "topic" })).EnsureSuccessStatusCode();
        await Json(await u.Client.PostAsJsonAsync("/api/ai/tags/redo", new { }));
        await RunBackgroundAsync();
        Assert.Equal("family:ai:topic,Sam:ai:topic", await Tags(u, "2024-05-01"));
    }

    [Fact]
    public async Task RedoingNeedsAiAndThemeTagsOn()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsJsonAsync("/api/ai/tags/redo", new { })).StatusCode);
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true, aiAutoTags = false });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/ai/tags/redo", new { })).StatusCode);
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
