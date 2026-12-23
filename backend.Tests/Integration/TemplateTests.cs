using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Writing templates: the person's own, encrypted, unique by name, kept in JSON exports; and AI prompts.</summary>
[Collection("app")]
public class TemplateTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<JsonElement>(); }

    [Fact]
    public async Task MakesChangesAndDeletesTemplatesEncrypted()
    {
        var u = await app.NewUserAsync();
        var made = await Json(await u.Client.PostAsJsonAsync("/api/templates", new { name = "Evening check-in", content = "## Best part of today\n\n## Tomorrow I will\n" }));
        var id = made.GetProperty("id").GetString();
        Assert.Equal("Evening check-in", made.GetProperty("name").GetString());
        // Same name in other letters: taken.
        Assert.Equal(HttpStatusCode.Conflict, (await u.Client.PostAsJsonAsync("/api/templates", new { name = "evening CHECK-IN", content = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/templates", new { name = "  ", content = "x" })).StatusCode);

        var row = await app.WithDb(db => db.EntryTemplates.SingleAsync(t => t.UserId == u.UserId));
        Assert.DoesNotContain("Evening", row.NameEncrypted);
        Assert.DoesNotContain("Best part", row.ContentEncrypted);

        (await u.Client.PutAsJsonAsync($"/api/templates/{id}", new { name = "Evening", content = "## Best part\n" })).EnsureSuccessStatusCode();
        var list = await Json(await u.Client.GetAsync("/api/templates"));
        Assert.Equal("Evening", list[0].GetProperty("name").GetString());
        Assert.Equal("## Best part\n", list[0].GetProperty("content").GetString());

        // As the default for new days, then deleted: the default goes too.
        (await u.Client.PutAsJsonAsync("/api/settings", new { defaultTemplate = id })).EnsureSuccessStatusCode();
        Assert.Equal(id, (await Json(await u.Client.GetAsync("/api/settings"))).GetProperty("defaultTemplate").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync($"/api/templates/{id}")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/settings"))).GetProperty("defaultTemplate").ValueKind);
    }

    [Fact]
    public async Task TheDefaultIsABuiltInOrYourOwn()
    {
        var u = await app.NewUserAsync();
        var other = await app.NewUserAsync();
        var theirs = (await Json(await other.Client.PostAsJsonAsync("/api/templates", new { name = "Theirs", content = "x" }))).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/settings", new { defaultTemplate = theirs })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/settings", new { defaultTemplate = "made-up" })).StatusCode);
        (await u.Client.PutAsJsonAsync("/api/settings", new { defaultTemplate = "gratitude" })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync("/api/settings", new { defaultTemplate = "" })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/settings"))).GetProperty("defaultTemplate").ValueKind);
        // Nobody else's templates are seen or changed.
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/templates"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.PutAsJsonAsync($"/api/templates/{theirs}", new { name = "Mine now", content = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.DeleteAsync($"/api/templates/{theirs}")).StatusCode);
    }

    [Fact]
    public async Task TemplatesGoInTheJsonExportAndComeBack()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-11-01", new { content = "A day.", baseVersion = 0 });
        await Json(await u.Client.PostAsJsonAsync("/api/templates", new { name = "Gratitude plus", content = "1. \n2. \n3. \n" }));
        var export = await (await u.Client.GetAsync("/api/export?format=json")).Content.ReadAsStringAsync();
        Assert.Contains("Gratitude plus", export);

        var fresh = await app.NewUserAsync();
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(export)), "file", "journal.json" } })
        {
            var parsed = await Json(await fresh.Client.PostAsync("/api/import/parse", form));
            Assert.Equal("Gratitude plus", parsed.GetProperty("templates")[0].GetProperty("name").GetString());
        }
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(export)), "file", "journal.json" }, { new StringContent("false"), "preview" } })
            Assert.Equal(1, (await Json(await fresh.Client.PostAsync("/api/import", form))).GetProperty("templates").GetInt32());
        // Importing again adds no second copy.
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(export)), "file", "journal.json" }, { new StringContent("false"), "preview" } })
            Assert.Equal(0, (await Json(await fresh.Client.PostAsync("/api/import", form))).GetProperty("templates").GetInt32());
        var list = await Json(await fresh.Client.GetAsync("/api/templates"));
        Assert.Equal("1. \n2. \n3. \n", Assert.Single(list.EnumerateArray()).GetProperty("content").GetString());
    }

    [Fact]
    public async Task AiPromptsOnlyForPeopleWhoOptedIn()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsync("/api/ai/prompts?today=2026-11-05", null)).StatusCode);
        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        var r = await Json(await u.Client.PostAsync("/api/ai/prompts?today=2026-11-05", null));
        Assert.Equal(3, r.GetProperty("prompts").GetArrayLength());
    }
}
