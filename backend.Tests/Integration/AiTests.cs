using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Services.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Integration;

[Collection("app")]
public class AiTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private async Task RunBackgroundAsync()
    {
        // Pretend the entries were last edited long enough ago to be picked up.
        await app.WithDb(db => db.Entries.ExecuteUpdateAsync(s => s.SetProperty(e => e.UpdatedAt, DateTime.UtcNow.AddMinutes(-10))));
        var svc = new AiBackgroundService(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Ai,
            app.Services.GetRequiredService<Journal.Services.BusyTracker>(),
            app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AiBackgroundService>>());
        while (await svc.RunOnceAsync(CancellationToken.None)) { }
    }

    [Fact]
    public async Task NothingGoesToTheAiUntilTheUserOptsIn()
    {
        var u = await app.NewUserAsync();
        var marker = "optin-marker-" + Guid.NewGuid().ToString("N");
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-01", new { content = marker, baseVersion = 0 });
        await RunBackgroundAsync();
        Assert.False(app.Ai.SawText(marker));
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsJsonAsync("/api/ai/ask", new { question = "anything?" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsync("/api/ai/entries/2026-10-01/process", null)).StatusCode);

        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await RunBackgroundAsync();
        Assert.True(app.Ai.SawText(marker));
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-10-01"));
        Assert.Equal("You wrote about your day.", day.GetProperty("summary").GetString());
        Assert.False(day.GetProperty("aiStale").GetBoolean());
        Assert.Contains(day.GetProperty("tags").EnumerateArray(), t => t.GetProperty("name").GetString() == "Sam" && t.GetProperty("source").GetString() == "ai");
    }

    [Fact]
    public async Task OptingOutStopsAllAiUseAndCanDeleteAiData()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-02", new { content = "first text", baseVersion = 0 });
        await RunBackgroundAsync();

        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = false });
        var marker = "after-optout-" + Guid.NewGuid().ToString("N");
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-02", new { content = marker, baseVersion = 1 });
        await RunBackgroundAsync();
        Assert.False(app.Ai.SawText(marker));
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsJsonAsync("/api/ai/ask", new { question = marker })).StatusCode);

        var raw = await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).Select(a => a.SummaryEncrypted).SingleAsync());
        Assert.NotNull(raw);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.DeleteAsync("/api/ai/data")).StatusCode);
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-10-02"));
        Assert.Equal(JsonValueKind.Null, day.GetProperty("summary").ValueKind);
        Assert.DoesNotContain(day.GetProperty("tags").EnumerateArray(), t => t.GetProperty("source").GetString() == "ai");
        Assert.Equal(0, await app.WithDb(db => db.EntryAiData.CountAsync(a => a.UserId == u.UserId)));
    }

    [Fact]
    public async Task AiDataIsEncryptedAtRest()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-03", new { content = "beach day", baseVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync("/api/ai/entries/2026-10-03/process", null)).StatusCode);
        var e = await app.WithDb(db => db.EntryAiData.Where(x => x.UserId == u.UserId).SingleAsync());
        Assert.StartsWith("v1.", e.SummaryEncrypted);
        Assert.DoesNotContain("wrote about", e.SummaryEncrypted);
        Assert.StartsWith("v1.", e.EmbeddingEncrypted);
    }

    [Fact]
    public async Task AiDataIsKeptApartAndNeverTouchesTheEntry()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-06", new { content = "a walk with Sam", baseVersion = 0 });
        var before = await app.WithDb(db => db.Entries.AsNoTracking().Where(x => x.UserId == u.UserId).SingleAsync());
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync("/api/ai/entries/2026-10-06/process", null)).StatusCode);

        var after = await app.WithDb(db => db.Entries.AsNoTracking().Where(x => x.UserId == u.UserId).SingleAsync());
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(before.ContentEncrypted, after.ContentEncrypted);
        var data = await app.WithDb(db => db.EntryAiData.AsNoTracking().SingleAsync(a => a.EntryId == after.Id));
        Assert.Equal(u.UserId, data.UserId);
        Assert.Equal(after.ContentHash, data.ProcessedHash);
        Assert.NotNull(data.SummaryEncrypted);

        // The summary and AI tags still show everywhere the day does.
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-10-06"));
        Assert.Equal("You wrote about your day.", day.GetProperty("summary").GetString());
        Assert.Contains(day.GetProperty("tags").EnumerateArray(), t => t.GetProperty("source").GetString() == "ai");
        var feed = await Json(await u.Client.GetAsync("/api/entries"));
        Assert.Contains(feed.GetProperty("entries").EnumerateArray(), d => d.GetProperty("summary").GetString() == "You wrote about your day.");

        // Deleting the day removes its AI data too.
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync("/api/entries/2026-10-06")).StatusCode);
        Assert.False(await app.WithDb(db => db.EntryAiData.AnyAsync(a => a.EntryId == after.Id)));
    }

    [Fact]
    public async Task AFailureIsRecordedAndAnEditTriesAgainWithoutWaiting()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true, aiSearch = false });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-07", new { content = "first", baseVersion = 0 });
        app.Ai.FailSummaries = "The AI server didn't answer.";
        try { await RunBackgroundAsync(); }
        finally { app.Ai.FailSummaries = null; }
        var failed = await Json(await u.Client.GetAsync("/api/entries/2026-10-07"));
        Assert.Equal("The AI server didn't answer.", failed.GetProperty("aiError").GetString());
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("summary").ValueKind);

        // The failure was a while ago (but less than the 30-minute retry); then the person edits.
        await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AttemptAt, DateTime.UtcNow.AddMinutes(-15))));
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-07", new { content = "first, then more", baseVersion = 1 });
        await RunBackgroundAsync();
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-10-07"));
        Assert.Equal("You wrote about your day.", day.GetProperty("summary").GetString());
        Assert.Equal(JsonValueKind.Null, day.GetProperty("aiError").ValueKind);
    }

    [Fact]
    public async Task RemovedAiTagsDontComeBack()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-04", new { content = "with Sam", baseVersion = 0 });
        await u.Client.PostAsync("/api/ai/entries/2026-10-04/process", null);
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-04/tags", new { names = new[] { "daily life" } });   // user removes "Sam"
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-04", new { content = "with Sam, edited", baseVersion = 1 });
        await u.Client.PostAsync("/api/ai/entries/2026-10-04/process", null);
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-10-04"));
        Assert.DoesNotContain(day.GetProperty("tags").EnumerateArray(), t => t.GetProperty("name").GetString() == "Sam");
    }

    [Fact]
    public async Task AiProcessingSkipsSummariesOrTagsWhenTurnedOff()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true, aiAutoTags = false });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-05", new { content = "text", baseVersion = 0 });
        await u.Client.PostAsync("/api/ai/entries/2026-10-05/process", null);
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-10-05"));
        Assert.Equal("You wrote about your day.", day.GetProperty("summary").GetString());
        Assert.Empty(day.GetProperty("tags").EnumerateArray());
    }

    [Fact]
    public async Task AskAnswersFromTheRightEntriesWithSources()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-08-10", new { content = "Spent the afternoon at the beach, swam in the ocean.", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-08-11", new { content = "Long meeting at work.", baseVersion = 0 });
        await RunBackgroundAsync();   // makes embeddings

        app.Ai.Clear();
        var r = await u.Client.PostAsJsonAsync("/api/ai/ask", new { question = "When was I last at the beach?" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal("You went to the beach [2026-08-10].", body.GetProperty("answer").GetString());
        Assert.Equal("semantic", body.GetProperty("method").GetString());
        Assert.Equal("2026-08-10", body.GetProperty("sources")[0].GetProperty("date").GetString());
        Assert.True(app.Ai.SawText("swam in the ocean"));
    }

    [Fact]
    public async Task AskNeverIncludesOtherUsersEntries()
    {
        var a = await app.NewUserAsync();
        var b = await app.NewUserAsync();
        var secret = "beach secret of a " + Guid.NewGuid().ToString("N");
        await a.Client.PutAsJsonAsync("/api/entries/2026-08-12", new { content = secret, baseVersion = 0 });
        await b.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await b.Client.PutAsJsonAsync("/api/entries/2026-08-12", new { content = "my own beach day", baseVersion = 0 });
        app.Ai.Clear();
        Assert.Equal(HttpStatusCode.OK, (await b.Client.PostAsJsonAsync("/api/ai/ask", new { question = "beach?" })).StatusCode);
        Assert.False(app.Ai.SawText(secret));
    }

    [Fact]
    public async Task AskRespectsTheReadMyJournalSetting()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true, aiSearch = false });
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsJsonAsync("/api/ai/ask", new { question = "hi" })).StatusCode);
    }

    [Fact]
    public async Task AskValidatesTheQuestion()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/ai/ask", new { question = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/ai/ask", new { question = new string('x', 2001) })).StatusCode);
    }

    [Fact]
    public async Task StatusReportsServerAndUserState()
    {
        var u = await app.NewUserAsync();
        var s = await Json(await u.Client.GetAsync("/api/ai/status"));
        Assert.True(s.GetProperty("serverConfigured").GetBoolean());
        Assert.False(s.GetProperty("enabled").GetBoolean());
    }
}
