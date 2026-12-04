using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Journal.Tests.Integration;

/// <summary>Templates, reading a file for review, and the AI finding days in a loosely structured document.</summary>
[Collection("app")]
public class ImportReviewTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static MultipartFormDataContent Form(string name, string text, params (string key, string value)[] fields)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        return form;
    }

    [Theory]
    [InlineData("md", "journal-import-template.md")]
    [InlineData("docx", "journal-import-template.docx")]
    [InlineData("json", "journal-import-template.json")]
    public async Task TemplatesDownload(string format, string fileName)
    {
        var u = await app.NewUserAsync();
        var r = await u.Client.GetAsync($"/api/import/template?format={format}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(fileName, r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/import/template?format=pdf")).StatusCode);
    }

    [Fact]
    public async Task ReadingAFileForReviewChangesNothing()
    {
        var u = await app.NewUserAsync();
        var r = await u.Client.PostAsync("/api/import/parse", Form("j.md", "# 2026-05-01\n\nTags: garden\n\nPlanted *tomatoes*.\n"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var day = Assert.Single((await Json(r)).GetProperty("days").EnumerateArray());
        Assert.Equal("2026-05-01", day.GetProperty("date").GetString());
        Assert.Equal("Planted *tomatoes*.\n", day.GetProperty("content").GetString());
        Assert.Equal("garden", day.GetProperty("tags")[0].GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/2026-05-01")).StatusCode);
    }

    private static async Task<JsonElement> WaitForAsync(HttpClient c, string id)
    {
        for (var i = 0; i < 100; i++)
        {
            var s = await Json(await c.GetAsync($"/api/import/ai/{id}"));
            if (s.GetProperty("status").GetString() != "running") return s;
            await Task.Delay(50);
        }
        throw new TimeoutException();
    }

    [Fact]
    public async Task TheAiFindsTheDaysAndTheTextStaysExactlyAsWritten()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        const string doc = "My notes\n\nDay 2026-03-01\nWent *sledding* with Sam.\n\nOn 2026-03-02 we stayed in, and it snowed.\nHot chocolate.\n";
        var start = await u.Client.PostAsync("/api/import/ai", Form("notes.md", doc, ("year", "2026")));
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var id = (await Json(start)).GetProperty("id").GetString()!;

        var stranger = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync($"/api/import/ai/{id}")).StatusCode);

        var done = await WaitForAsync(u.Client, id);
        Assert.Equal("done", done.GetProperty("status").GetString());
        var days = done.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(2, days.Count);
        Assert.Equal("Went *sledding* with Sam.\n", days[0].GetProperty("content").GetString());
        Assert.Equal("On 2026-03-02 we stayed in, and it snowed.\nHot chocolate.\n", days[1].GetProperty("content").GetString());
        Assert.Equal("My notes\n", done.GetProperty("undated").GetString());
        Assert.True(app.Ai.SawText("4| Went *sledding* with Sam."));

        // The result is handed over once, then forgotten. Nothing was imported.
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"/api/import/ai/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync("/api/entries/2026-03-01")).StatusCode);
    }

    [Fact]
    public async Task NothingGoesToTheAiUnlessThePersonTurnedItOn()
    {
        var u = await app.NewUserAsync();
        var marker = "private-" + Guid.NewGuid().ToString("N");
        var r = await u.Client.PostAsync("/api/import/ai", Form("notes.txt", "Day 2026-03-01\n" + marker));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.False(app.Ai.SawText(marker));
    }

    [Fact]
    public async Task TheAiOnlyTakesDocumentsThatNeedStructuring()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsync("/api/import/ai", Form("x.json", "{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsync("/api/import/ai", Form("x.md", "   \n"))).StatusCode);
    }

    [Fact]
    public async Task TheReviewedDaysImportAsJson()
    {
        var u = await app.NewUserAsync();
        var json = """{"format":"journal-export","version":1,"exportedAt":"2026-03-03T00:00:00Z","entries":[{"date":"2026-03-01","content":"Edited in review.","tags":["snow"]}]}""";
        var form = Form("reviewed.json", json, ("preview", "false"), ("conflict", "append"));
        Assert.Equal(HttpStatusCode.OK, (await u.Client.PostAsync("/api/import", form)).StatusCode);
        var day = await Json(await u.Client.GetAsync("/api/entries/2026-03-01"));
        Assert.Equal("Edited in review.\n", day.GetProperty("content").GetString());
    }
}
