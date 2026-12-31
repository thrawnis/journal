using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Entries dated only to a month or a year.</summary>
[Collection("app")]
public class PeriodEntryTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<JsonElement> Create(TestApp.User u, string period, string? title, string? content = null)
    {
        var r = await u.Client.PostAsJsonAsync("/api/entries", new { period, title, content });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await Json(r);
    }

    private static async Task<JsonElement> SaveDay(TestApp.User u, string date, string content) =>
        (await Json(await u.Client.PutAsJsonAsync($"/api/entries/{date}", new { content, baseVersion = 0 }))).GetProperty("entry");

    [Fact]
    public async Task CreatesSeveralTitledEntriesForAMonthAndSavesThemLikeDays()
    {
        var u = await app.NewUserAsync();
        var a = await Create(u, "2019-06", "Moving house", "Boxes.");
        var b = await Create(u, "2019-06", "Work", null);
        Assert.Equal("month", a.GetProperty("precision").GetString());
        Assert.Equal("2019-06", a.GetProperty("period").GetString());
        Assert.Equal("2019-06-01", a.GetProperty("date").GetString());
        Assert.Equal("Moving house", a.GetProperty("title").GetString());
        Assert.NotEqual(a.GetProperty("id").GetString(), b.GetProperty("id").GetString());

        // Saved by id, with the same version checks as days.
        var id = a.GetProperty("id").GetString();
        var saved = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{id}", new { content = "Boxes everywhere.", baseVersion = 1 }));
        Assert.Equal(2, saved.GetProperty("entry").GetProperty("version").GetInt32());
        var stale = await u.Client.PutAsJsonAsync($"/api/entries/{id}", new { content = "Old", baseVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("Boxes everywhere.\n", (await Json(stale)).GetProperty("current").GetProperty("content").GetString());

        // A day on the 1st is a different entry.
        await SaveDay(u, "2019-06-01", "A real day.");
        Assert.Equal("A real day.\n", (await Json(await u.Client.GetAsync("/api/entries/2019-06-01"))).GetProperty("content").GetString());
        Assert.Equal("Boxes everywhere.\n", (await Json(await u.Client.GetAsync($"/api/entries/{id}"))).GetProperty("content").GetString());

        var list = await Json(await u.Client.GetAsync("/api/entries/periods"));
        Assert.Equal(2, list.GetArrayLength());
        // Not on the calendar, in "on this day", or in the day count.
        var dates = await Json(await u.Client.GetAsync("/api/entries/dates"));
        Assert.Equal(["2019-06-01"], dates.EnumerateArray().Select(d => d.GetProperty("date").GetString()));
        Assert.Equal(1, (await Json(await u.Client.GetAsync("/api/entries/stats?today=2026-12-04"))).GetProperty("entries").GetInt32());
    }

    [Fact]
    public async Task PeriodDatesCountMonthAndYearEntriesForTheCalendar()
    {
        var u = await app.NewUserAsync();
        await Create(u, "2019-06", "Moving house", "Boxes.");
        await Create(u, "2019-06", null, null);
        await Create(u, "2019", "The whole year", null);
        await SaveDay(u, "2019-06-10", "A day.");
        var other = await app.NewUserAsync();
        await Create(other, "2019-06", "Someone else's", null);
        await Create(other, "2020-02", null, null);

        var marks = await Json(await u.Client.GetAsync("/api/entries/period-dates"));
        Assert.Equal(
            [("2019", "year", 1), ("2019-06", "month", 2)],
            marks.EnumerateArray().Select(m => (m.GetProperty("period").GetString(), m.GetProperty("precision").GetString(), m.GetProperty("count").GetInt32())));
        // Dates and counts only: no titles.
        Assert.DoesNotContain("Moving", marks.GetRawText());
    }

    [Fact]
    public async Task TitlesAreEncryptedAndEntriesCanBeMovedTaggedAndDeleted()
    {
        var u = await app.NewUserAsync();
        var e = await Create(u, "2019", "Secret title", "Text.");
        var id = Guid.Parse(e.GetProperty("id").GetString()!);
        var row = await app.WithDb(db => db.Entries.SingleAsync(x => x.Id == id));
        Assert.StartsWith("v1.", row.TitleEncrypted);
        Assert.DoesNotContain("Secret", row.TitleEncrypted);
        Assert.Equal(DatePrecision.Year, row.Precision);
        Assert.Equal(new DateOnly(2019, 12, 31), row.PeriodEnd);

        var moved = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2018-03", title = "  New   title " }));
        Assert.Equal("2018-03", moved.GetProperty("period").GetString());
        Assert.Equal("New title", moved.GetProperty("title").GetString());
        Assert.Equal(new DateOnly(2018, 3, 31), (await app.WithDb(db => db.Entries.SingleAsync(x => x.Id == id))).PeriodEnd);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2018-13", title = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/entries", new { period = "2018-03-05/2018-03-01" })).StatusCode);

        var tagged = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{id}/tags", new { names = new[] { "family" } }));
        Assert.Equal("family", tagged.GetProperty("tags")[0].GetProperty("name").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.DeleteAsync($"/api/entries/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"/api/entries/{id}")).StatusCode);
    }

    [Fact]
    public async Task OtherPeopleCantSeeOrChangeThem()
    {
        var owner = await app.NewUserAsync();
        var other = await app.NewUserAsync();
        var id = (await Create(owner, "2019", "Mine", "Private.")).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/entries/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await other.Client.PutAsJsonAsync($"/api/entries/{id}", new { content = "x", baseVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2020", title = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/entries/{id}/tags", new { names = new[] { "x" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/entries/{id}")).StatusCode);
        Assert.Equal(0, (await Json(await other.Client.GetAsync("/api/entries/periods"))).GetArrayLength());
        Assert.Equal("Private.\n", (await Json(await owner.Client.GetAsync($"/api/entries/{id}"))).GetProperty("content").GetString());
    }

    [Fact]
    public async Task TheFeedPlacesThemAtTheStartOfTheirPeriodAndPagesThroughTies()
    {
        var u = await app.NewUserAsync();
        await SaveDay(u, "2019-07-02", "July day");
        await SaveDay(u, "2019-06-10", "June day");
        await SaveDay(u, "2019-06-01", "First of June");
        for (var i = 1; i <= 3; i++) await Create(u, "2019-06", $"June {i}", "x");
        await Create(u, "2019", "The year", "y");
        await SaveDay(u, "2018-12-31", "Old");

        var seen = new List<string>();
        string? before = null;
        for (var guard = 0; guard < 10; guard++)
        {
            var page = await Json(await u.Client.GetAsync($"/api/entries?limit=2{(before is null ? "" : "&before=" + Uri.EscapeDataString(before))}"));
            seen.AddRange(page.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("title").GetString() ?? e.GetProperty("date").GetString()!));
            if (!page.GetProperty("hasMore").GetBoolean()) break;
            before = page.GetProperty("nextBefore").GetString();
        }
        Assert.Equal(["2019-07-02", "2019-06-10", "2019-06-01", "June 3", "June 2", "June 1", "The year", "2018-12-31"], seen);
    }

    [Fact]
    public async Task TheFeedCanOpenAtADateAndPageTowardsNewerEntries()
    {
        var u = await app.NewUserAsync();
        await SaveDay(u, "2019-07-02", "July day");
        await SaveDay(u, "2019-06-10", "June day");
        await SaveDay(u, "2019-06-01", "First of June");
        var months = new List<JsonElement>();
        for (var i = 1; i <= 3; i++) months.Add(await Create(u, "2019-06", $"June {i}", "x"));
        await Create(u, "2019", "The year", "y");
        var old = await SaveDay(u, "2018-12-31", "Old");
        static string Name(JsonElement e) => e.GetProperty("title").GetString() ?? e.GetProperty("date").GetString()!;

        async Task<List<string>> Newer(string after)
        {
            var seen = new List<string>();
            for (var guard = 0; guard < 10; guard++)
            {
                var page = await Json(await u.Client.GetAsync($"/api/entries?limit=2&after={Uri.EscapeDataString(after)}"));
                // Each page is newest first, and sits just above what's already shown.
                seen.InsertRange(0, page.GetProperty("entries").EnumerateArray().Select(Name));
                if (!page.GetProperty("hasMore").GetBoolean()) break;
                after = page.GetProperty("nextAfter").GetString()!;
            }
            return seen;
        }

        // From the oldest entry up: everything above it, in feed order, nothing twice.
        Assert.Equal(["2019-07-02", "2019-06-10", "2019-06-01", "June 3", "June 2", "June 1", "The year"],
            await Newer($"2018-12-31~0~{old.GetProperty("id").GetString()}"));
        // From part-way through several entries for the same month.
        Assert.Equal(["2019-07-02", "2019-06-10", "2019-06-01", "June 3"], await Newer($"2019-06-01~1~{months[1].GetProperty("id").GetString()}"));
        // From a date: everything after it.
        Assert.Equal(["2019-07-02", "2019-06-10"], await Newer("2019-06-01"));
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/entries?after=2019-06-01&before=2019-06-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.GetAsync("/api/entries?after=June")).StatusCode);
    }

    [Fact]
    public async Task SearchFindsThemByTitleAndOverlappingDates()
    {
        var u = await app.NewUserAsync();
        await Create(u, "2019-06", "Moving house", "Boxes.");
        var r = await Json(await u.Client.GetAsync("/api/search?q=moving&from=2019-06-15&to=2019-06-20"));
        var hit = r.GetProperty("results").EnumerateArray().Single();
        Assert.Equal("2019-06", hit.GetProperty("period").GetString());
        Assert.Equal("Moving house", hit.GetProperty("title").GetString());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/search?q=moving&from=2019-07-01"))).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task SearchSnippetsLeaveOutQuoteMarks()
    {
        var u = await app.NewUserAsync();
        await Create(u, "2019-06", null, "A walk.\n\n> The best view\n> comes after the climb, 5 > 3.\n\nHome.");
        var hit = (await Json(await u.Client.GetAsync("/api/search?q=climb"))).GetProperty("results").EnumerateArray().Single();
        var snippet = hit.GetProperty("snippet").GetString()!;
        Assert.Contains("comes after the climb, 5 > 3.", snippet);
        Assert.DoesNotContain("> The", snippet);
        var at = hit.GetProperty("highlights")[0];
        Assert.Equal("climb", snippet.Substring(at[0].GetInt32(), at[1].GetInt32()));
    }

    [Fact]
    public async Task ExportAndImportKeepThemWhole()
    {
        var a = await app.NewUserAsync();
        await Create(a, "2019-06", "Moving *house*", "Boxes.");
        await Create(a, "2019-06", "Second", "More.");
        await Create(a, "2019", "Title only");
        await SaveDay(a, "2019-06-01", "A day.");
        foreach (var format in new[] { "md", "docx", "zip", "json", "txt" })
        {
            var bytes = await (await a.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
            var b = await app.NewUserAsync();
            var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", $"j.{format}" }, { new StringContent("false"), "preview" } };
            Assert.Equal(HttpStatusCode.OK, (await b.Client.PostAsync("/api/import", form)).StatusCode);
            var periods = await Json(await b.Client.GetAsync("/api/entries/periods"));
            var got = periods.EnumerateArray().Select(e => $"{e.GetProperty("period").GetString()}|{e.GetProperty("title").GetString()}").OrderBy(x => x).ToList();
            Assert.Equal(["2019-06|Moving *house*", "2019-06|Second", "2019|Title only"], got);
            Assert.Equal("A day.\n", (await Json(await b.Client.GetAsync("/api/entries/2019-06-01"))).GetProperty("content").GetString());

            // Importing the same file again changes nothing.
            var again = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", $"j.{format}" }, { new StringContent("true"), "preview" } };
            var dry = await Json(await b.Client.PostAsync("/api/import", again));
            Assert.Equal(0, dry.GetProperty("created").GetInt32());
        }
    }

    [Fact]
    public async Task ParsePointsOutPartialDatesAndReadsRanges()
    {
        var u = await app.NewUserAsync();
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("# June 1–5, 2019 — A trip\n\nA trip.\n\n# 2019\n\nThe year.\n\n# 2019-07-01\n\nA day.\n")), "file", "j.md" } };
        var r = await Json(await u.Client.PostAsync("/api/import/parse", form));
        var days = r.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(["year", "range", "day"], days.Select(d => d.GetProperty("precision").GetString()));
        Assert.Contains("year", days[0].GetProperty("note").GetString());
        // A range of dates is an entry of its own: nothing to check.
        Assert.Equal("2019-06-01", days[1].GetProperty("date").GetString());
        Assert.Equal("2019-06-05", days[1].GetProperty("end").GetString());
        Assert.Equal("A trip", days[1].GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, days[1].GetProperty("note").ValueKind);
        Assert.Equal(JsonValueKind.Null, days[2].GetProperty("note").ValueKind);
        Assert.Equal(0, await app.WithDb(db => db.Entries.CountAsync(e => e.UserId == u.UserId)));
    }
}
