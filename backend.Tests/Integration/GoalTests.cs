using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Journal.Tests.Integration;

[Collection("app")]
public class GoalTests(TestApp app)
{
    [Fact]
    public async Task GoalsAreSetAndTheirProgressComesWithTheStats()
    {
        var u = await app.NewUserAsync();
        var none = await (await u.Client.GetAsync("/api/entries/stats?today=2026-12-23")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, none.GetProperty("goal").ValueKind);

        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/settings", new { goalDaysPerWeek = 8 })).StatusCode);
        var s = await (await u.Client.PutAsJsonAsync("/api/settings", new { goalDaysPerWeek = 4, goalWordsPerDay = 3 })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4, s.GetProperty("goalDaysPerWeek").GetInt32());

        await u.Client.PutAsJsonAsync("/api/entries/2026-12-21", new { content = "one two three four", baseVersion = 0 });
        await u.Client.PutAsJsonAsync("/api/entries/2026-12-23", new { content = "just two", baseVersion = 0 });
        var goal = (await (await u.Client.GetAsync("/api/entries/stats?today=2026-12-23")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("goal");
        Assert.Equal(2, goal.GetProperty("daysThisWeek").GetInt32());
        Assert.Equal(2, goal.GetProperty("wordsToday").GetInt32());
        Assert.Equal(4, goal.GetProperty("daysPerWeek").GetInt32());
        Assert.Equal(3, goal.GetProperty("wordsPerDay").GetInt32());
    }
}
