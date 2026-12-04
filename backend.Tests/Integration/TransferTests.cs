using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Journal.Tests.Integration;

[Collection("app")]
public class TransferTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<HttpResponseMessage> Import(TestApp.User u, string name, byte[] content, bool preview, string conflict = "append", string? defaultDate = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        form.Add(new StringContent(preview ? "true" : "false"), "preview");
        form.Add(new StringContent(conflict), "conflict");
        if (defaultDate is not null) form.Add(new StringContent(defaultDate), "defaultDate");
        return await u.Client.PostAsync("/api/import", form);
    }

    private const string Md = "# Journal\n\n# Monday, June 1, 2026\n\n*Tags: hiking*\n\nUp the **mountain**.\n\n# 2026-06-02\n\nRest day.\n";

    [Fact]
    public async Task PreviewChangesNothingThenImportCreatesDays()
    {
        var u = await app.NewUserAsync();
        var preview = await Json(await Import(u, "j.md", Encoding.UTF8.GetBytes(Md), preview: true));
        Assert.True(preview.GetProperty("dryRun").GetBoolean());
        Assert.Equal(2, preview.GetProperty("created").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/2026-06-01")).StatusCode);

        var done = await Json(await Import(u, "j.md", Encoding.UTF8.GetBytes(Md), preview: false));
        Assert.Equal(2, done.GetProperty("created").GetInt32());
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-06-01"));
        Assert.Equal("Up the **mountain**.\n", day.GetProperty("content").GetString());
        Assert.Equal("hiking", day.GetProperty("tags")[0].GetProperty("name").GetString());
        Assert.Equal("import", day.GetProperty("tags")[0].GetProperty("source").GetString());

        // Importing the same file again changes nothing.
        var again = await Json(await Import(u, "j.md", Encoding.UTF8.GetBytes(Md), preview: false));
        Assert.Equal(2, again.GetProperty("unchanged").GetInt32());
    }

    [Fact]
    public async Task ConflictModesAppendReplaceOrSkip()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-06-02", new { content = "Already here", baseVersion = 0 });
        Assert.Equal(1, (await Json(await Import(u, "j.md", Encoding.UTF8.GetBytes(Md), false, "skip"))).GetProperty("skipped").GetInt32());
        Assert.Equal("Already here\n", (await Json(await u.Client.GetAsync("/api/entries/2026-06-02"))).GetProperty("content").GetString());

        await Import(u, "j.md", Encoding.UTF8.GetBytes(Md), false, "append");
        Assert.Equal("Already here\n\nRest day.\n", (await Json(await u.Client.GetAsync("/api/entries/2026-06-02"))).GetProperty("content").GetString());

        var md2 = "# 2026-06-02\n\nReplaced.\n";
        Assert.Equal(1, (await Json(await Import(u, "k.md", Encoding.UTF8.GetBytes(md2), false, "replace"))).GetProperty("replaced").GetInt32());
        Assert.Equal("Replaced.\n", (await Json(await u.Client.GetAsync("/api/entries/2026-06-02"))).GetProperty("content").GetString());
        // The replaced text is recoverable.
        var revs = await Json(await u.Client.GetAsync("/api/entries/2026-06-02/revisions"));
        Assert.Contains(revs.EnumerateArray(), r => r.GetProperty("reason").GetString() == "import");
    }

    [Fact]
    public async Task UndatedFilesNeedADay()
    {
        var u = await app.NewUserAsync();
        var r = await Import(u, "notes.txt", Encoding.UTF8.GetBytes("No dates in here"), false);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("No dates", (await Json(r)).GetProperty("message").GetString());
        var ok = await Import(u, "notes.txt", Encoding.UTF8.GetBytes("No dates in here"), false, defaultDate: "2026-06-10");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync("/api/entries/2026-06-10")).StatusCode);
    }

    [Theory]
    [InlineData("md")]
    [InlineData("txt")]
    [InlineData("docx")]
    [InlineData("zip")]
    [InlineData("json")]
    public async Task EveryExportImportsBackIntoAnEmptyAccount(string format)
    {
        var a = await app.NewUserAsync();
        await a.Client.PutAsJsonAsync("/api/entries/2026-07-01", new { content = "First **day** of July.\n\n- swim\n- read\n", baseVersion = 0 });
        await a.Client.PutAsJsonAsync("/api/entries/2026-07-02/tags", new { names = new[] { "summer" } });
        await a.Client.PutAsJsonAsync("/api/entries/2026-07-02", new { content = "Second day.", baseVersion = 1 });
        var export = await a.Client.GetAsync($"/api/export?format={format}&tags=true");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var bytes = await export.Content.ReadAsByteArrayAsync();
        Assert.Equal($"journal-{DateTime.UtcNow:yyyy-MM-dd}.{format}", export.Content.Headers.ContentDisposition?.FileNameStar ?? export.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        var b = await app.NewUserAsync();
        var result = await Json(await Import(b, "journal." + format, bytes, preview: false));
        Assert.Equal(2, result.GetProperty("created").GetInt32());
        var day1 = await Json(await b.Client.GetAsync("/api/entries/2026-07-01"));
        Assert.Contains("First", day1.GetProperty("content").GetString());
        Assert.Contains("swim", day1.GetProperty("content").GetString());
        var day2 = await Json(await b.Client.GetAsync("/api/entries/2026-07-02"));
        Assert.Equal("summer", day2.GetProperty("tags")[0].GetProperty("name").GetString());
        if (format != "txt") Assert.Contains("**day**", day1.GetProperty("content").GetString());
    }

    [Fact]
    public async Task ExportLimitIsPerPerson()
    {
        var a = await app.NewUserAsync();
        var b = await app.NewUserAsync();
        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 11 && last != HttpStatusCode.TooManyRequests; i++)
            last = (await a.Client.GetAsync("/api/export?format=txt")).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.Equal(HttpStatusCode.OK, (await b.Client.GetAsync("/api/export?format=txt")).StatusCode);   // same address, different person
    }

    [Fact]
    public async Task ExportRefusesUnknownFormatsWithoutLoggingAnExport()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/export?format=pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync("/api/export?format=Markdown")).StatusCode);
        var events = await app.WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.AuditEvents, a => a.UserId == u.UserId && a.Event == "EXPORT"));
        Assert.Equal(1, events);
    }

    [Fact]
    public async Task ImportedSummariesGoWithTheAiDataNotTheEntry()
    {
        var u = await app.NewUserAsync();
        var json = """{"format":"journal-export","version":1,"exportedAt":"2026-07-11T00:00:00Z","entries":[{"date":"2026-07-10","content":"Picnic.","tags":[],"summary":"You had a picnic."}]}""";
        Assert.Equal(HttpStatusCode.OK, (await Import(u, "j.json", Encoding.UTF8.GetBytes(json), preview: false)).StatusCode);
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-07-10"));
        Assert.Equal("You had a picnic.", day.GetProperty("summary").GetString());
        Assert.False(day.GetProperty("aiStale").GetBoolean());   // it describes exactly this text
        var data = await app.WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.EntryAiData, a => a.UserId == u.UserId));
        Assert.StartsWith("v1.", data.SummaryEncrypted);

        // Exports include AI summaries unless asked not to.
        var exported = await (await u.Client.GetAsync("/api/export?format=json")).Content.ReadAsStringAsync();
        Assert.Contains("You had a picnic.", exported);
        var without = await (await u.Client.GetAsync("/api/export?format=json&summaries=false")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("You had a picnic.", without);
    }

    [Fact]
    public async Task ExportCanBeLimitedToADateRange()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-08-01", new { content = "August", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-01", new { content = "September", baseVersion = 0 });
        var md = await (await u.Client.GetAsync("/api/export?format=md&from=2026-09-01")).Content.ReadAsStringAsync();
        Assert.Contains("September", md);
        Assert.DoesNotContain("August", md);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/export?format=pdf")).StatusCode);
    }

    [Fact]
    public async Task BadFilesGetClearMessages()
    {
        var u = await app.NewUserAsync();
        var r = await Import(u, "x.pdf", Encoding.UTF8.GetBytes("%PDF"), true);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains(".docx", (await Json(r)).GetProperty("message").GetString());
        var bad = await Import(u, "x.docx", Encoding.UTF8.GetBytes("not really word"), true);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }
}
