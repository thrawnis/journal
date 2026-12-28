using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Journal.Services.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Integration;

/// <summary>Each journal's settings: the default journal, private journals, and reminders for a journal not written in.</summary>
[Collection("app")]
public class JournalSettingsTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<int> NewJournal(TestApp.User u, string name)
    {
        var r = await u.Client.PostAsJsonAsync("/api/tags/journals", new { name });
        r.EnsureSuccessStatusCode();
        return (await Json(r)).GetProperty("id").GetInt32();
    }

    private static List<string> JournalNames(JsonElement entry) =>
        entry.GetProperty("tags").EnumerateArray().Where(t => t.TryGetProperty("journal", out var j) && j.ValueKind == JsonValueKind.True)
            .Select(t => t.GetProperty("name").GetString()!).ToList();

    private static async Task<JsonElement> Save(TestApp.User u, string key, string text, int baseVersion = 0)
    {
        var r = await u.Client.PutAsJsonAsync($"/api/entries/{key}", new { content = text, baseVersion });
        r.EnsureSuccessStatusCode();
        return (await Json(r)).GetProperty("entry");
    }

    private static async Task<List<string>> FeedTexts(TestApp.User u) =>
        (await Json(await u.Client.GetAsync("/api/entries?limit=50"))).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("content").GetString()!.Trim()).ToList();

    [Fact]
    public async Task NewWritingStartsInTheDefaultJournalButImportsDont()
    {
        var u = await app.NewUserAsync();
        var travel = await NewJournal(u, "Travel");
        (await u.Client.PutAsJsonAsync("/api/journals/default", new { id = travel })).EnsureSuccessStatusCode();
        var listed = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().Single(t => t.GetProperty("id").GetInt32() == travel);
        Assert.True(listed.GetProperty("isDefault").GetBoolean());

        // Writing that comes in whole gets its hashtag; the editor puts it there for the rest, so what's saved is kept as it is.
        var made = await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-04", title = "April", content = "Spring." }));
        Assert.Equal("#Travel\n\nSpring.\n", made.GetProperty("content").GetString());
        Assert.Equal(["Travel"], JournalNames(made));
        Assert.Empty(JournalNames(await Save(u, "2025-04-01", "First day")));
        // Nothing written yet (an entry just made, a blank day tagged): no hashtag, so it doesn't count as written.
        Assert.Equal("", (await Json(await u.Client.PostAsJsonAsync("/api/entries", new { period = "2025-05" }))).GetProperty("content").GetString());
        var tagged = await Json(await u.Client.PutAsJsonAsync("/api/entries/2025-04-02/tags", new { names = new[] { "beach" } }));
        Assert.Empty(JournalNames(tagged));
        Assert.Contains(tagged.GetProperty("tags").EnumerateArray(), t => t.GetProperty("name").GetString() == "beach");

        // Imported entries bring their own journals.
        var file = Encoding.UTF8.GetBytes("# Monday, May 5, 2025\n\nImported day\n");
        var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", "j.md" } };
        form.Add(new StringContent("false"), "preview");
        (await u.Client.PostAsync("/api/import", form)).EnsureSuccessStatusCode();
        Assert.Empty(JournalNames((await Json(await u.Client.GetAsync("/api/entries/day/2025-05-05")))[0]));

        // No default: nothing is added.
        (await u.Client.PutAsJsonAsync("/api/journals/default", new { id = (int?)null })).EnsureSuccessStatusCode();
        Assert.Empty(JournalNames(await Save(u, "2025-04-03", "Home again")));
    }

    [Fact]
    public async Task APrivateJournalCantBeTheDefault()
    {
        var u = await app.NewUserAsync();
        var diary = await NewJournal(u, "Diary");
        (await u.Client.PutAsJsonAsync("/api/journals/default", new { id = diary })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).StatusCode);
        (await u.Client.PutAsJsonAsync("/api/journals/default", new { id = (int?)null })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/journals/default", new { id = diary })).StatusCode);
        // Someone else's journal can't be anything of theirs.
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync("/api/journals/default", new { id = diary })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = false })).StatusCode);
    }

    [Fact]
    public async Task PrivateJournalsAreHiddenUntilThePersonConfirmsItsThem()
    {
        var u = await app.NewUserAsync();
        var diary = await NewJournal(u, "Diary");
        var secret = await Save(u, "2024-06-01", "My secret plans");
        var secretId = secret.GetProperty("id").GetString()!;
        (await u.Client.PutAsJsonAsync($"/api/entries/{secretId}/tags", new { names = new[] { "Diary" } })).EnsureSuccessStatusCode();
        await Save(u, "2024-06-02", "An ordinary day");

        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();
        var status = await Json(await u.Client.GetAsync("/api/journals/private"));
        Assert.Equal(1, status.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("shownUntil").ValueKind);

        // Hidden everywhere: the feed, the day, the entry itself, search, On this day, the Trash.
        Assert.Equal(["An ordinary day"], await FeedTexts(u));
        Assert.Empty((await Json(await u.Client.GetAsync("/api/entries/day/2024-06-01"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"/api/entries/{secretId}")).StatusCode);
        Assert.Equal(0, (await Json(await u.Client.GetAsync("/api/search?q=secret"))).GetProperty("total").GetInt32());
        Assert.Empty((await Json(await u.Client.GetAsync("/api/entries/on-this-day?date=2025-06-01"))).EnumerateArray());
        // Saving to it is answered as if it had been deleted elsewhere: nothing of it comes back.
        var blind = await u.Client.PutAsJsonAsync($"/api/entries/{secretId}", new { content = "changed", baseVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, blind.StatusCode);
        Assert.DoesNotContain("secret", await blind.Content.ReadAsStringAsync());

        // Writing in that day makes a new entry: the hidden one is never shown, changed or offered as a conflict.
        var fresh = await Save(u, "2024-06-01", "Another entry");
        Assert.NotEqual(secretId, fresh.GetProperty("id").GetString());
        Assert.Equal("Another entry", fresh.GetProperty("content").GetString()!.Trim());

        // It can't be shown by undoing it while hidden.
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.DeleteAsync($"/api/tags/{diary}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PutAsJsonAsync($"/api/tags/{diary}/kind", new { kind = "topic" })).StatusCode);

        // Showing them needs the person to confirm it's them.
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync("/api/journals/private/show", new { reauthToken = "made-up" })).StatusCode);
        var shown = await Json(await u.Client.PostAsJsonAsync("/api/journals/private/show", new { reauthToken = await TestApp.ReauthAsync(u) }));
        Assert.True(shown.GetProperty("shownUntil").GetDateTime() > DateTime.UtcNow.AddMinutes(25));
        Assert.Contains("My secret plans", await FeedTexts(u));
        Assert.Equal(1, (await Json(await u.Client.GetAsync("/api/search?q=secret"))).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync($"/api/entries/{secretId}")).StatusCode);

        // Its tag says it's private, so the app can show the entry closed.
        Assert.Contains((await Json(await u.Client.GetAsync($"/api/entries/{secretId}"))).GetProperty("tags").EnumerateArray(),
            t => t.GetProperty("private").GetBoolean() && t.GetProperty("kind").GetString() == "journal");

        // And hidden again.
        (await u.Client.PostAsync("/api/journals/private/hide", null)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("My secret plans", await FeedTexts(u));

        // Shown on this sign-in only (other devices sign in as other refresh-token families).
        await u.Client.PostAsJsonAsync("/api/journals/private/show", new { reauthToken = await TestApp.ReauthAsync(u) });
        var unlock = await app.WithDb(db => db.PrivateUnlocks.SingleAsync(x => x.UserId == u.UserId));
        var families = await app.WithDb(db => db.RefreshTokens.Where(r => r.UserId == u.UserId).Select(r => r.FamilyId).Distinct().ToListAsync());
        Assert.Equal([unlock.FamilyId], families);
        Assert.Contains("My secret plans", await FeedTexts(u));
    }

    [Fact]
    public async Task ImportsStillFindWhatsInAHiddenJournal()
    {
        var u = await app.NewUserAsync();
        var diary = await NewJournal(u, "Diary");
        var secret = await Save(u, "2024-07-01", "Already here");
        (await u.Client.PutAsJsonAsync($"/api/entries/{secret.GetProperty("id").GetString()}/tags", new { names = new[] { "Diary" } })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();

        var file = Encoding.UTF8.GetBytes("# Monday, July 1, 2024\n\nAlready here\n");
        var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", "j.md" } };
        form.Add(new StringContent("false"), "preview");
        form.Add(new StringContent("separate"), "conflict");
        var result = await Json(await u.Client.PostAsync("/api/import", form));
        Assert.Equal(0, result.GetProperty("created").GetInt32());
        Assert.Equal(1, await app.WithDb(db => db.Entries.IgnoreQueryFilters().CountAsync(e => e.UserId == u.UserId)));
    }

    [Fact]
    public async Task SigningOutEverywhereHidesThemAgain()
    {
        var u = await app.NewUserAsync();
        var diary = await NewJournal(u, "Diary");
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();
        (await u.Client.PostAsJsonAsync("/api/journals/private/show", new { reauthToken = await TestApp.ReauthAsync(u) })).EnsureSuccessStatusCode();
        Assert.Equal(1, await app.WithDb(db => db.PrivateUnlocks.CountAsync(x => x.UserId == u.UserId)));
        (await u.Client.PostAsync("/api/auth/logout-all", null)).EnsureSuccessStatusCode();
        Assert.Equal(0, await app.WithDb(db => db.PrivateUnlocks.CountAsync(x => x.UserId == u.UserId)));
    }

    // ── Reminders for a journal not written in ──

    private static DateTime LaTime(int year, int month, int day, int hour) =>
        new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Utc).AddHours(8);

    private async Task RunAsync(DateTime utcNow)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Reminders>().RunOnceAsync(utcNow);
    }

    [Fact]
    public async Task AJournalNotWrittenInForItsDaysGetsAReminder()
    {
        var u = await app.NewUserAsync();
        var address = $"me-{Guid.NewGuid():N}@example.com";
        (await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address })).EnsureSuccessStatusCode();
        (await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = app.Email.CodeFor(address) })).EnsureSuccessStatusCode();
        // Only journal reminders: no daily one.
        var status = await Json(await u.Client.PutAsJsonAsync("/api/reminders", new { daily = false }));
        Assert.False(status.GetProperty("daily").GetBoolean());

        var travel = await NewJournal(u, "Travel");
        var diary = await NewJournal(u, "Diary");
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/journals/{travel}/reminder", new { days = 0 })).StatusCode);
        (await u.Client.PutAsJsonAsync($"/api/journals/{travel}/reminder", new { days = 3 })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/reminder", new { days = 3 })).EnsureSuccessStatusCode();
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/private", new { @private = true })).EnsureSuccessStatusCode();
        var listed = (await Json(await u.Client.GetAsync("/api/tags"))).EnumerateArray().Single(t => t.GetProperty("id").GetInt32() == travel);
        Assert.Equal(3, listed.GetProperty("reminderDays").GetInt32());

        // Counted from the day it was set (today, in the test user's time zone).
        await app.WithDb(async db =>
        {
            foreach (var t in db.Tags.Where(t => t.UserId == u.UserId && t.ReminderDays != null)) t.ReminderSince = new DateOnly(2027, 3, 1);
            return await db.SaveChangesAsync();
        });
        var before = app.Email.To(address).Count;
        await RunAsync(LaTime(2027, 3, 3, 10));   // two days on: nothing yet
        Assert.Equal(before, app.Email.To(address).Count);

        await RunAsync(LaTime(2027, 3, 4, 8));    // three days, but before the reminder hour
        Assert.Equal(before, app.Email.To(address).Count);

        await RunAsync(LaTime(2027, 3, 4, 10));
        var mail = Assert.Single(app.Email.To(address).Skip(before));
        Assert.Equal("A reminder to write in 2 of your journals", mail.Subject);
        Assert.Contains("It's been 3 days since you wrote in your Travel journal.", mail.Text);
        Assert.Contains($"https://journal.test/?journal={travel}", mail.Text);
        // A private journal is never named.
        Assert.Contains("since you wrote in a private journal.", mail.Text);
        Assert.DoesNotContain("Diary", mail.Text + mail.Html + mail.Subject);
        Assert.StartsWith("https://journal.test/api/reminders/unsubscribe?", mail.UnsubscribeUrl);

        // Not again the next day, nor until its days have passed again.
        await RunAsync(LaTime(2027, 3, 5, 10));
        Assert.Single(app.Email.To(address).Skip(before));

        // Writing in a journal starts its count again.
        await app.WithDb(async db =>
        {
            foreach (var t in db.Tags.Where(t => t.UserId == u.UserId && t.ReminderDays != null)) t.ReminderSentOn = null;
            return await db.SaveChangesAsync();
        });
        var e = await Save(u, "2027-03-05", "On the road");
        (await u.Client.PutAsJsonAsync($"/api/entries/{e.GetProperty("id").GetString()}/tags", new { names = new[] { "Travel" } })).EnsureSuccessStatusCode();
        await app.WithDb(db => db.Entries.Where(x => x.UserId == u.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, LaTime(2027, 3, 5, 12))));
        await RunAsync(LaTime(2027, 3, 6, 10));
        var second = app.Email.To(address).Skip(before + 1).Single();
        Assert.Equal("A reminder to write in a private journal", second.Subject);

        // Turned off: no more.
        (await u.Client.PutAsJsonAsync($"/api/journals/{diary}/reminder", new { days = (int?)null })).EnsureSuccessStatusCode();
        await RunAsync(LaTime(2027, 3, 20, 10));
        var last = app.Email.To(address).Skip(before + 2).Single();
        Assert.Contains("Travel", last.Subject);
    }
}
