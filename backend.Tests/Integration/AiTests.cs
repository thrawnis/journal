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

    /// <summary>Asks, then polls until the answer is ready; returns the final poll ({state: "done", result} or {state: "error", message}).</summary>
    private static async Task<JsonElement> AskAsync(TestApp.User u, object request)
    {
        var start = await u.Client.PostAsJsonAsync("/api/ai/ask", request);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var id = (await Json(start)).GetProperty("id").GetString();
        for (var i = 0; i < 600; i++)
        {
            var poll = await Json(await u.Client.GetAsync($"/api/ai/ask/{id}"));
            if (poll.GetProperty("state").GetString() != "working") return poll;
            await Task.Delay(50);
        }
        throw new TimeoutException("Ask didn't finish.");
    }

    private static async Task<JsonElement> AnswerAsync(TestApp.User u, object request)
    {
        var poll = await AskAsync(u, request);
        Assert.Equal("done", poll.GetProperty("state").GetString());
        return poll.GetProperty("result");
    }

    private async Task RunBackgroundAsync()
    {
        // Pretend the entries were last edited long enough ago to be picked up.
        await app.WithDb(db => db.Entries.ExecuteUpdateAsync(s => s.SetProperty(e => e.UpdatedAt, DateTime.UtcNow.AddMinutes(-10))));
        // ...and any earlier AI attempt as happening before that edit, as it really did.
        var before = DateTime.UtcNow.AddMinutes(-11);
        await app.WithDb(db => db.EntryAiData.Where(a => a.AttemptAt > before).ExecuteUpdateAsync(s => s.SetProperty(a => a.AttemptAt, before)));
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

        // The edit dropped the summary of the earlier text, and nothing made a new one.
        var raw = await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).Select(a => a.SummaryEncrypted).SingleAsync());
        Assert.Null(raw);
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

        // Deleting the day for good removes its AI data too (it's kept while the day is in the Trash).
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync("/api/entries/2026-10-06")).StatusCode);
        Assert.True(await app.WithDb(db => db.EntryAiData.AnyAsync(a => a.EntryId == after.Id)));
        Assert.Equal(HttpStatusCode.OK, (await u.Client.DeleteAsync("/api/trash")).StatusCode);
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
        var status = await Json(await u.Client.GetAsync("/api/ai/status"));
        Assert.Equal(1, status.GetProperty("failed").GetInt32());
        Assert.Equal("The AI server didn't answer.", status.GetProperty("lastError").GetString());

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
    public async Task FailedEntriesCanBeRetriedAtOnce()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true, aiSearch = false });
        await u.Client.PutAsJsonAsync("/api/entries/2026-10-08", new { content = "down for a while", baseVersion = 0 });
        app.Ai.FailSummaries = "The AI server didn't answer.";
        try { await RunBackgroundAsync(); }
        finally { app.Ai.FailSummaries = null; }
        Assert.Equal(1, (await Json(await u.Client.GetAsync("/api/ai/status"))).GetProperty("failed").GetInt32());

        Assert.Equal(1, (await Json(await u.Client.PostAsync("/api/ai/retry", null))).GetProperty("queued").GetInt32());
        Assert.True(await app.WithDb(db => db.EntryAiData.AnyAsync(a => a.UserId == u.UserId && a.AttemptAt == null)));
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PostAsync("/api/ai/retry", null)).StatusCode);
        await RunBackgroundAsync();
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/ai/status"))).GetProperty("failed").GetInt32());
        Assert.Equal("You wrote about your day.", (await Json(await u.Client.GetAsync("/api/entries/2026-10-08"))).GetProperty("summary").GetString());
        Assert.Equal(0, (await Json(await u.Client.PostAsync("/api/ai/retry", null))).GetProperty("queued").GetInt32());
    }

    private async Task<(int status, JsonElement day)> GetDay(TestApp.User u, string key)
    {
        var r = await u.Client.GetAsync($"/api/entries/{key}");
        return ((int)r.StatusCode, await Json(r));
    }

    /// <summary>Runs the background pass as it is now, without pretending the entries were left alone.</summary>
    private async Task RunBackgroundNowAsync()
    {
        var svc = new AiBackgroundService(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Ai,
            app.Services.GetRequiredService<Journal.Services.BusyTracker>(),
            app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AiBackgroundService>>());
        while (await svc.RunOnceAsync(CancellationToken.None)) { }
    }

    [Fact]
    public async Task AnEditedEntryLosesItsOldSummaryAndIsSummarizedAgainOnceLeftAlone()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-01", new { content = "a quiet morning", baseVersion = 0 });
        await RunBackgroundAsync();
        Assert.Equal("You wrote about your day.", (await GetDay(u, "2026-09-01")).day.GetProperty("summary").GetString());

        var marker = "edited-" + Guid.NewGuid().ToString("N");
        var saved = await Json(await u.Client.PutAsJsonAsync("/api/entries/2026-09-01", new { content = "a quiet morning, then " + marker, baseVersion = 1 }));
        // Straight away: no summary of the earlier text, anywhere.
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("entry").GetProperty("summary").ValueKind);
        var (_, day) = await GetDay(u, "2026-09-01");
        Assert.Equal(JsonValueKind.Null, day.GetProperty("summary").ValueKind);
        Assert.True(day.GetProperty("aiStale").GetBoolean());
        var export = await (await u.Client.GetAsync("/api/export?format=json")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("You wrote about your day.", export);
        Assert.Null(await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).Select(a => a.SummaryEncrypted).SingleAsync()));

        // Not while the person may still be writing...
        await RunBackgroundNowAsync();
        Assert.False(app.Ai.SawText(marker));
        // ...but once the entry has been left alone for a while.
        await RunBackgroundAsync();
        Assert.True(app.Ai.SawText(marker));
        (_, day) = await GetDay(u, "2026-09-01");
        Assert.Equal("You wrote about your day.", day.GetProperty("summary").GetString());
        Assert.False(day.GetProperty("aiStale").GetBoolean());
    }

    [Fact]
    public async Task WithSummariesOffAnOldSummaryIsNeverPassedOffAsCurrent()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-02", new { content = "first", baseVersion = 0 });
        await RunBackgroundAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiAutoSummary = false });
        // Put back a summary of the earlier text, as an older version of the app could leave it.
        var stale = await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).Select(a => a.SummaryEncrypted).SingleAsync());
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-02", new { content = "first, changed", baseVersion = 1 });
        await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).ExecuteUpdateAsync(s => s.SetProperty(a => a.SummaryEncrypted, stale)));

        await RunBackgroundAsync();   // tags and search are still on, so it's processed, but not summarized
        var (_, day) = await GetDay(u, "2026-09-02");
        Assert.False(day.GetProperty("aiStale").GetBoolean());
        Assert.Equal(JsonValueKind.Null, day.GetProperty("summary").ValueKind);
        Assert.Null(await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).Select(a => a.SummaryEncrypted).SingleAsync()));
    }

    [Fact]
    public async Task MovingOrRetitlingAMonthEntryHasItSummarizedAgainWithItsTitle()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        var created = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2019-06", title = "Boxes", content = "Packing." }));
        var id = created.GetProperty("id").GetString();
        await RunBackgroundAsync();
        Assert.True(app.Ai.SawText("titled \"Boxes\""));

        var marker = "Title-" + Guid.NewGuid().ToString("N");
        await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2019-07", title = marker });
        var (_, entry) = await GetDay(u, id!);
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("summary").ValueKind);
        await RunBackgroundAsync();
        Assert.True(app.Ai.SawText(marker));
        (_, entry) = await GetDay(u, id!);
        Assert.Equal("You wrote about your day.", entry.GetProperty("summary").GetString());

        // Saving the same period and title again changes nothing.
        await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2019-07", title = marker });
        (_, entry) = await GetDay(u, id!);
        Assert.Equal("You wrote about your day.", entry.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task TheUpgradeDropsSummariesAlreadyOutOfDate()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-03", new { content = "kept", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-04", new { content = "will be out of date", baseVersion = 0 });
        await RunBackgroundAsync();
        // As an older version left things: a summary whose text has since changed.
        var outOfDate = await app.WithDb(db => db.Entries.Where(e => e.UserId == u.UserId && e.EntryDate == new DateOnly(2026, 9, 4)).Select(e => e.Id).SingleAsync());
        await app.WithDb(db => db.EntryAiData.Where(a => a.EntryId == outOfDate).ExecuteUpdateAsync(s => s.SetProperty(a => a.ProcessedHash, "old-hash")));

        await app.WithDb(db => db.Database.ExecuteSqlRawAsync(Journal.Migrations.ClearStaleSummaries.Sql));

        var rows = await app.WithDb(db => db.EntryAiData.AsNoTracking().Where(a => a.UserId == u.UserId).ToListAsync());
        Assert.NotNull(rows.Single(a => a.EntryId != outOfDate).SummaryEncrypted);
        var cleared = rows.Single(a => a.EntryId == outOfDate);
        Assert.Null(cleared.SummaryEncrypted);
        Assert.Null(cleared.ProcessedHash);
        // ...and it's summarized again.
        await RunBackgroundAsync();
        Assert.Equal("You wrote about your day.", (await GetDay(u, "2026-09-04")).day.GetProperty("summary").GetString());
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
        var body = await AnswerAsync(u, new { question = "When was I last at the beach?" });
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
        await AnswerAsync(b, new { question = "beach?" });
        Assert.False(app.Ai.SawText(secret));
    }

    [Fact]
    public async Task AskWithAnOverviewReadsEveryEntryInPartsAndCountsExactly()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        for (var d = 1; d <= 20; d++)
            await u.Client.PutAsJsonAsync($"/api/entries/2025-03-{d:00}", new { content = $"Day {d}: " + new string('w', 900) + $" marker{d}", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2024-12-01", new { content = "Outside the range.", baseVersion = 0 });
        (await u.Client.PutAsJsonAsync("/api/entries/2025-03-02/tags", new { names = new[] { "hiking" } })).EnsureSuccessStatusCode();

        app.Ai.Clear();
        app.Ai.PlanReply = "{\"approach\":\"all\",\"ranges\":[{\"from\":\"2025-03-01\",\"to\":\"2025-03-31\"}],\"keywords\":[],\"tags\":[],\"detail\":\"full\",\"focus\":\"everything\"}";
        app.Ai.ContextTokens = 2000;   // a small local model: about 3,800 characters a request
        app.Ai.NotesCalls = 0;
        try
        {
            var body = await AnswerAsync(u, new { question = "Summarize my March" });
            // The planner was told what the journal holds, never its text.
            var plan = app.Ai.Plans[^1];
            Assert.Contains("21 entries", plan);
            Assert.Contains("hiking (1)", plan);
            Assert.DoesNotContain("marker", plan);

            var coverage = body.GetProperty("coverage");
            Assert.Equal("all", coverage.GetProperty("approach").GetString());
            Assert.Equal(20, coverage.GetProperty("read").GetInt32());
            Assert.True(coverage.GetProperty("parts").GetInt32() > 1);
            Assert.True(app.Ai.NotesCalls > 1);
            Assert.Equal(20, body.GetProperty("sources").GetArrayLength());
            for (var d = 1; d <= 20; d++) Assert.True(app.Ai.SawText($"marker{d}"), $"day {d} wasn't read");
            Assert.False(app.Ai.SawText("Outside the range."));
            Assert.True(app.Ai.SawText("20 entries (20 days written about)"));   // exact counts from the app
            Assert.Equal("2025-03-01", body.GetProperty("from").GetString());
        }
        finally { app.Ai.PlanReply = null; app.Ai.ContextTokens = null; }
    }

    [Fact]
    public async Task AskReadsInSmallerPartsWhenTheModelSaysItsTooLong()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        for (var d = 1; d <= 6; d++)
            await u.Client.PutAsJsonAsync($"/api/entries/2025-05-{d:00}", new { content = $"Note {d} " + new string('x', 1500), baseVersion = 0 });
        app.Ai.PlanReply = "{\"approach\":\"all\",\"ranges\":[]}";
        app.Ai.ContextTokens = 20_000;   // says it's big...
        app.Ai.TooLongAbove = 6000;      // ...but takes far less
        try
        {
            var body = await AnswerAsync(u, new { question = "What did I write?" });
            Assert.Equal(6, body.GetProperty("coverage").GetProperty("read").GetInt32());
            Assert.True(body.GetProperty("coverage").GetProperty("parts").GetInt32() > 1);
        }
        finally { app.Ai.PlanReply = null; app.Ai.ContextTokens = null; app.Ai.TooLongAbove = null; }
    }

    [Fact]
    public async Task AskNeverSeesHiddenPrivateJournalsOrJournalNames()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        var r = await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "SecretDiaryName" });
        var diary = (await Json(r)).GetProperty("id").GetInt32();
        var hidden = "private beach thought " + Guid.NewGuid().ToString("N");
        var saved = await Json(await u.Client.PutAsJsonAsync("/api/entries/2026-07-01", new { content = hidden, baseVersion = 0 }));
        var id = saved.GetProperty("entry").GetProperty("id").GetString();
        (await u.Client.PutAsJsonAsync($"/api/entries/{id}/tags", new { names = new[] { "SecretDiaryName" } })).EnsureSuccessStatusCode();
        await u.Client.PutAsJsonAsync("/api/entries/2026-07-02", new { content = "open beach day", baseVersion = 0 });
        // A journal that isn't private is never named to the AI either.
        await u.Client.PostAsJsonAsync("/api/tags/journals", new { name = "OpenJournalName" });
        await u.Client.PutAsJsonAsync("/api/entries/2026-07-02/tags", new { names = new[] { "OpenJournalName" } });
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();

        app.Ai.Clear();
        app.Ai.PlanReply = "{\"approach\":\"all\"}";
        try
        {
            var body = await AnswerAsync(u, new { question = "Tell me about the beach", readAll = true });
            Assert.False(app.Ai.SawText(hidden));
            Assert.True(app.Ai.SawText("open beach day"));
            Assert.False(app.Ai.SawText("SecretDiaryName"));
            Assert.False(app.Ai.SawText("OpenJournalName"));
            Assert.Equal(1, body.GetProperty("coverage").GetProperty("read").GetInt32());
        }
        finally { app.Ai.PlanReply = null; }
    }

    [Fact]
    public async Task AskJobsBelongToWhoeverAskedAndCanBeStopped()
    {
        var a = await app.NewUserAsync();
        var b = await app.NewUserAsync();
        await a.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        var start = await a.Client.PostAsJsonAsync("/api/ai/ask", new { question = "anything?" });
        var id = (await Json(start)).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/ai/ask/{id}")).StatusCode);
        await b.Client.DeleteAsync($"/api/ai/ask/{id}");   // does nothing to someone else's
        Assert.NotEqual(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/ai/ask/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.Client.DeleteAsync($"/api/ai/ask/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/ai/ask/{id}")).StatusCode);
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
