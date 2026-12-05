using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Several equal entries on one day, and entries that cover a range of days.</summary>
[Collection("app")]
public class RangeAndSameDayTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<JsonElement> Create(TestApp.User u, string period, string? title = null, string? content = null)
    {
        var r = await u.Client.PostAsJsonAsync("/api/entries", new { period, title, content });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await Json(r);
    }

    private static async Task<JsonElement> Save(TestApp.User u, string key, string content, int baseVersion = 0) =>
        (await Json(await u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content, baseVersion }))).GetProperty("entry");

    private static async Task<List<string>> Feed(TestApp.User u, string query = "") =>
        (await Json(await u.Client.GetAsync("/api/entries?" + query))).GetProperty("entries").EnumerateArray()
            .Select(e => $"{e.GetProperty("period").GetString()} {e.GetProperty("content").GetString()!.Trim()}").ToList();

    private static async Task<List<string>> DayTexts(TestApp.User u, string date) =>
        (await Json(await u.Client.GetAsync($"/api/entries/day/{date}"))).EnumerateArray().Select(e => e.GetProperty("content").GetString()!.Trim()).ToList();

    private static async Task<HttpResponseMessage> Import(TestApp.User u, string name, byte[] content, bool preview = false, string conflict = "append")
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(content), "file", name } };
        form.Add(new StringContent(preview ? "true" : "false"), "preview");
        form.Add(new StringContent(conflict), "conflict");
        return await u.Client.PostAsync("/api/import", form);
    }

    [Fact]
    public async Task ADayCanHaveSeveralEqualEntries()
    {
        var u = await app.NewUserAsync();
        var first = await Save(u, "2025-03-01", "Morning.");
        var second = await Create(u, "2025-03-01");
        Assert.Equal("day", second.GetProperty("precision").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("title").ValueKind);   // days have no title
        var id = second.GetProperty("id").GetString();
        await Save(u, id!, "Evening.", 1);
        await Create(u, "2025-03-01", content: "Night.");

        Assert.Equal(["Morning.", "Evening.", "Night."], await DayTexts(u, "2025-03-01"));
        // The feed shows each, newest made first within the day.
        Assert.Equal(["2025-03-01 Night.", "2025-03-01 Evening.", "2025-03-01 Morning."], await Feed(u));
        // The day's words are counted together; it's one day written.
        Assert.Equal(3, (await Json(await u.Client.GetAsync("/api/entries/dates")))[0].GetProperty("words").GetInt32());
        Assert.Equal(1, (await Json(await u.Client.GetAsync("/api/entries/stats?today=2025-03-01"))).GetProperty("entries").GetInt32());

        // A date names the day's first entry, so a blank day can be written in by date.
        Assert.Equal(first.GetProperty("id").GetString(), (await Json(await u.Client.GetAsync("/api/entries/2025-03-01"))).GetProperty("id").GetString());
        // Deleting by date takes only that one; the others stay.
        await u.Client.DeleteAsync("/api/entries/2025-03-01");
        Assert.Equal(["Evening.", "Night."], await DayTexts(u, "2025-03-01"));
        Assert.Equal(id, (await Json(await u.Client.GetAsync("/api/entries/2025-03-01"))).GetProperty("id").GetString());

        // A day's entry can be moved to another day, or to a range.
        var moved = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2025-03-02", title = "ignored" }));
        Assert.Equal("2025-03-02", moved.GetProperty("period").GetString());
        Assert.Equal(JsonValueKind.Null, moved.GetProperty("title").ValueKind);
        Assert.Equal(["Night."], await DayTexts(u, "2025-03-01"));

        var other = await app.NewUserAsync();
        Assert.Equal(0, (await Json(await other.Client.GetAsync("/api/entries/day/2025-03-01"))).GetArrayLength());
    }

    [Fact]
    public async Task RangesSitAtTheirFirstDayAndAreFoundByOverlap()
    {
        var u = await app.NewUserAsync();
        var trip = await Create(u, "2025-06-01/2025-06-05", "  Coast   trip ", "Sea every day.");
        Assert.Equal("range", trip.GetProperty("precision").GetString());
        Assert.Equal("2025-06-01/2025-06-05", trip.GetProperty("period").GetString());
        Assert.Equal("Coast trip", trip.GetProperty("title").GetString());
        var id = Guid.Parse(trip.GetProperty("id").GetString()!);
        var row = await app.WithDb(db => db.Entries.SingleAsync(e => e.Id == id));
        Assert.Equal(DatePrecision.Range, row.Precision);
        Assert.Equal(new DateOnly(2025, 6, 5), row.PeriodEnd);
        Assert.DoesNotContain("Coast", row.TitleEncrypted);

        await Save(u, "2025-06-01", "Day one.");
        await Save(u, "2025-06-03", "Day three.");
        await Create(u, "2025-06", "June", "The month.");
        // Newest first; at the same first day: the day's entries, then ranges, then the month.
        Assert.Equal(["2025-06-03 Day three.", "2025-06-01 Day one.", "2025-06-01/2025-06-05 Sea every day.", "2025-06 The month."], await Feed(u));
        // Paging keeps that order, one entry at a time.
        var seen = new List<string>();
        string? before = null;
        do
        {
            var page = await Json(await u.Client.GetAsync("/api/entries?limit=1" + (before is null ? "" : $"&before={before}")));
            seen.AddRange(page.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("period").GetString()!));
            before = page.GetProperty("hasMore").GetBoolean() ? page.GetProperty("nextBefore").GetString() : null;
        } while (before is not null);
        Assert.Equal(["2025-06-03", "2025-06-01", "2025-06-01/2025-06-05", "2025-06"], seen);
        Assert.Equal(["2025-06-01/2025-06-05", "2025-06"], (await Feed(u, "kind=periods")).Select(x => x.Split(' ')[0]));

        // Searching a date range finds any range that overlaps it.
        var hits = await Json(await u.Client.GetAsync("/api/search?q=sea&from=2025-06-04&to=2025-06-10"));
        Assert.Equal("2025-06-01/2025-06-05", hits.GetProperty("results")[0].GetProperty("period").GetString());
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/search?q=sea&from=2025-06-06"))).GetProperty("total").GetInt32());

        // For the calendar: where each range is (dates only).
        var marks = await Json(await u.Client.GetAsync("/api/entries/period-dates"));
        Assert.Contains(marks.EnumerateArray(), m => m.GetProperty("period").GetString() == "2025-06-01/2025-06-05" && m.GetProperty("precision").GetString() == "range");
        // Linked to by title, and listed with the month and year entries.
        Assert.Equal(id.ToString(), (await Json(await u.Client.GetAsync("/api/entries/by-title?title=coast%20trip"))).GetProperty("id").GetString());
        Assert.Contains((await Json(await u.Client.GetAsync("/api/entries/periods"))).EnumerateArray(), e => e.GetProperty("precision").GetString() == "range");

        // Moved to other days; a range must end after it starts.
        var moved = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2025-07-30/2025-08-02", title = "Coast trip" }));
        Assert.Equal("2025-07-30/2025-08-02", moved.GetProperty("period").GetString());
        Assert.Equal(new DateOnly(2025, 8, 2), (await app.WithDb(db => db.Entries.SingleAsync(e => e.Id == id))).PeriodEnd);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/entries/{id}/period", new { period = "2025-08-02/2025-07-30" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-08-02/2025-08-02" })).StatusCode);
    }

    [Theory]
    [InlineData("md")]
    [InlineData("txt")]
    [InlineData("docx")]
    [InlineData("zip")]
    [InlineData("json")]
    public async Task SameDayEntriesAndRangesGoThroughEveryFormat(string format)
    {
        var a = await app.NewUserAsync();
        await Save(a, "2025-09-01", "Morning.");
        await Create(a, "2025-09-01", content: "Evening.");
        await Create(a, "2025-09-10/2025-09-14", "Hiking — the north loop", "Tents.");
        await Create(a, "2025-12-28/2026-01-03", null, "Over new year.");
        await a.Client.PutAsJsonAsync("/api/entries/2025-09-01/mood", new { mood = 4 });

        var bytes = await (await a.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
        var b = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await Import(b, $"j.{format}", bytes)).StatusCode);
        Assert.Equal(["Morning.", "Evening."], await DayTexts(b, "2025-09-01"));
        var ranges = (await Json(await b.Client.GetAsync("/api/entries/periods"))).EnumerateArray()
            .Select(e => (e.GetProperty("period").GetString(), e.GetProperty("title").GetString())).OrderBy(x => x.Item1).ToList();
        Assert.Equal([("2025-09-10/2025-09-14", "Hiking — the north loop"), ("2025-12-28/2026-01-03", "")], ranges);
        var moods = (await Json(await b.Client.GetAsync("/api/entries/moods"))).EnumerateArray().ToList();
        Assert.Equal("2025-09-01", Assert.Single(moods).GetProperty("date").GetString());

        // Importing the same file again changes nothing.
        var again = await Json(await Import(b, $"j.{format}", bytes));
        Assert.Equal(0, again.GetProperty("created").GetInt32());
        Assert.Equal(["Morning.", "Evening."], await DayTexts(b, "2025-09-01"));
    }

    [Fact]
    public async Task ImportMatchesTheEntryThatHoldsTheTextAndAddsTheRest()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-02-02", "Already here.");
        var file = Encoding.UTF8.GetBytes("# 2025-02-02\n\nSomething new.\n\n# 2025-02-02\n\nAlready here.\n");
        var preview = await Json(await Import(u, "j.md", file, preview: true));
        Assert.Equal(["create", "unchanged"], preview.GetProperty("days").EnumerateArray().Select(d => d.GetProperty("action").GetString()));
        Assert.Equal(["Already here."], await DayTexts(u, "2025-02-02"));

        await Import(u, "j.md", file);
        Assert.Equal(["Already here.", "Something new."], await DayTexts(u, "2025-02-02"));
    }

    [Fact]
    public async Task SeparateKeepsNewTextAsItsOwnEntryAndHandsBackEachRowsRef()
    {
        var u = await app.NewUserAsync();
        await Save(u, "2025-04-04", "Kept as it is.");
        var json = JsonSerializer.Serialize(new
        {
            format = "journal-export", version = 1, entries = new object[]
            {
                new { date = "2025-04-04", content = "Kept as it is.", @ref = "r1" },
                new { date = "2025-04-04", content = "Something else.", @ref = "r2" },
                new { date = "2025-04-05", content = "A new day.", @ref = "r3" },
            },
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        var preview = await Json(await Import(u, "r.json", bytes, preview: true, conflict: "separate"));
        var rows = preview.GetProperty("days").EnumerateArray().ToDictionary(d => d.GetProperty("ref").GetString()!, d => d.GetProperty("action").GetString());
        Assert.Equal(new Dictionary<string, string?> { ["r1"] = "unchanged", ["r2"] = "create", ["r3"] = "create" }, rows);

        await Import(u, "r.json", bytes, conflict: "separate");
        Assert.Equal(["Kept as it is.", "Something else."], await DayTexts(u, "2025-04-04"));
        // Appending instead adds the new text to the day's entry.
        var other = await app.NewUserAsync();
        await Save(other, "2025-04-04", "Kept as it is.");
        await Save(other, "2025-04-06", "Before.");
        await Import(other, "a.md", Encoding.UTF8.GetBytes("# 2025-04-06\n\nAfter.\n"), conflict: "append");
        Assert.Equal(["Before.\n\nAfter."], await DayTexts(other, "2025-04-06"));
        // The ref is the review screen's own: never exported.
        Assert.DoesNotContain("\"ref\"", await (await u.Client.GetAsync("/api/export?format=json")).Content.ReadAsStringAsync());
    }
}
