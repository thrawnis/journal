using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

[Collection("app")]
public class BlurTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private const string Text = "A normal morning. I got the diagnosis back from the clinic today. Then lunch with Sam.";
    private const string Sentence = "I got the diagnosis back from the clinic today.";

    [Fact]
    public async Task AWholeEntryIsBlurredWithoutChangingItsVersion()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-01", new { content = "Private things.", baseVersion = 0 });
        var e = await Json(await u.Client.PutAsJsonAsync("/api/entries/2026-09-01/blur", new { blurred = true }));
        Assert.True(e.GetProperty("blurred").GetBoolean());
        Assert.Equal(1, e.GetProperty("version").GetInt32());
        Assert.True((await Json(await u.Client.GetAsync("/api/entries/2026-09-01"))).GetProperty("blurred").GetBoolean());

        // Someone else can't see or change it.
        var other = await app.NewUserAsync();
        var id = e.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/entries/{id}/blur", new { blurred = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsync($"/api/entries/{id}/blur-suggestion/dismiss", null)).StatusCode);
        Assert.True((await Json(await u.Client.GetAsync($"/api/entries/{id}"))).GetProperty("blurred").GetBoolean());
    }

    [Fact]
    public async Task ShowingBlurredTextNeedsTheIdentityCheck()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/entries/blurred/show", new { reauthToken = "made-up" })).StatusCode);
        var token = await TestApp.ReauthAsync(u);
        var ok = await Json(await u.Client.PostAsJsonAsync("/api/entries/blurred/show", new { reauthToken = token }));
        Assert.Equal(30, ok.GetProperty("minutes").GetInt32());
        // A confirmation is used once.
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/entries/blurred/show", new { reauthToken = token })).StatusCode);
    }

    [Fact]
    public async Task TheAiSuggestsPassagesToBlurOnlyFromTheTextAndNotAgainOnceTurnedDown()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-02", new { content = Text, baseVersion = 0 });
        (await u.Client.PostAsync("/api/ai/entries/2026-09-02/process", null)).EnsureSuccessStatusCode();

        var e = await Json(await u.Client.GetAsync("/api/entries/2026-09-02"));
        var s = e.GetProperty("blurSuggestion");
        Assert.False(s.GetProperty("whole").GetBoolean());
        // The made-up quote isn't in the entry, so it's dropped.
        var part = Assert.Single(s.GetProperty("parts").EnumerateArray());
        Assert.Equal(Sentence, part.GetProperty("quote").GetString());
        Assert.Equal("health", part.GetProperty("topic").GetString());

        // Stored encrypted, like everything the AI makes.
        var raw = await app.WithDb(db => db.EntryAiData.Where(a => a.UserId == u.UserId).Select(a => a.BlurSuggestionEncrypted).SingleAsync());
        Assert.DoesNotContain("diagnosis", raw);

        // "No thanks": gone, and not suggested again.
        var id = e.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsync($"/api/entries/{id}/blur-suggestion/dismiss", null)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-02"))).GetProperty("blurSuggestion").ValueKind);
        (await u.Client.PostAsync("/api/ai/entries/2026-09-02/process", null)).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-02"))).GetProperty("blurSuggestion").ValueKind);
    }

    [Fact]
    public async Task SuggestionsGoAwayWhenTheTextChangesOrIsBlurred()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-03", new { content = Text, baseVersion = 0 });
        await u.Client.PostAsync("/api/ai/entries/2026-09-03/process", null);
        Assert.NotEqual(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-03"))).GetProperty("blurSuggestion").ValueKind);

        // Accepted: the passage is marked in the text, so the suggestion no longer fits (and isn't made again).
        var marked = Text.Replace(Sentence, "||" + Sentence + "||");
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-03", new { content = marked, baseVersion = 1 });
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-03"))).GetProperty("blurSuggestion").ValueKind);
        await u.Client.PostAsync("/api/ai/entries/2026-09-03/process", null);
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-03"))).GetProperty("blurSuggestion").ValueKind);

        // A whole-entry suggestion is hidden once the entry is blurred.
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-04", new { content = "This day was all about my health. " + Sentence, baseVersion = 0 });
        await u.Client.PostAsync("/api/ai/entries/2026-09-04/process", null);
        Assert.True((await Json(await u.Client.GetAsync("/api/entries/2026-09-04"))).GetProperty("blurSuggestion").GetProperty("whole").GetBoolean());
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-04/blur", new { blurred = true });
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-04"))).GetProperty("blurSuggestion").ValueKind);
    }

    [Fact]
    public async Task OnlyTheChosenTopicsAreAskedAbout()
    {
        var u = await app.NewUserAsync();
        var settings = await Json(await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true, aiBlurTopics = new[] { "sexual", "mental" } }));
        Assert.Equal(["sexual", "mental"], settings.GetProperty("aiBlurTopics").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/settings", new { aiBlurTopics = new[] { "gossip" } })).StatusCode);

        // The fake AI calls the diagnosis "health", which this person didn't choose.
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-05", new { content = Text, baseVersion = 0 });
        await u.Client.PostAsync("/api/ai/entries/2026-09-05/process", null);
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/entries/2026-09-05"))).GetProperty("blurSuggestion").ValueKind);

        // Turned off: the AI isn't asked at all.
        await u.Client.PutAsJsonAsync("/api/settings", new { aiBlurSuggest = false });
        app.Ai.Clear();
        var marker = "no-blur-ask-" + Guid.NewGuid().ToString("N");
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-06", new { content = marker, baseVersion = 0 });
        await u.Client.PostAsync("/api/ai/entries/2026-09-06/process", null);
        lock (app.Ai.Sent) Assert.DoesNotContain(app.Ai.Sent, m => m.Contains("Blur:"));
    }

    [Fact]
    public async Task ListsSayWhenSomethingIsBlurredAndSnippetsLoseTheMarks()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-07", new { content = "Walked the dog. ||Talked to the lawyer|| about blurtest.", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-08", new { content = "Nothing to hide about blurtest.", baseVersion = 0 });
        var res = await Json(await u.Client.GetAsync("/api/search?q=blurtest"));
        var hits = res.GetProperty("results").EnumerateArray().ToDictionary(h => h.GetProperty("date").GetString()!);
        Assert.True(hits["2026-09-07"].GetProperty("blurred").GetBoolean());
        Assert.DoesNotContain("||", hits["2026-09-07"].GetProperty("snippet").GetString());
        Assert.False(hits["2026-09-08"].GetProperty("blurred").GetBoolean());
    }

    [Fact]
    public async Task BlurringSurvivesExportAndImport()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-09", new { content = "Some ||hidden|| words.", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-10", new { content = "All of it.", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-09-10/blur", new { blurred = true });
        foreach (var format in new[] { "md", "txt", "docx", "zip", "json" })
        {
            var file = await u.Client.GetByteArrayAsync($"/api/export?format={format}");
            var other = await app.NewUserAsync();
            using var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", $"journal.{format}" }, { new StringContent("false"), "preview" } };
            (await other.Client.PostAsync("/api/import", form)).EnsureSuccessStatusCode();
            var a = await Json(await other.Client.GetAsync("/api/entries/2026-09-09"));
            var b = await Json(await other.Client.GetAsync("/api/entries/2026-09-10"));
            Assert.Contains("||hidden||", a.GetProperty("content").GetString());
            Assert.False(a.GetProperty("blurred").GetBoolean());
            Assert.True(b.GetProperty("blurred").GetBoolean(), format);
        }
    }
}
