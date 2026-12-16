using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Journal.Controllers;
using Journal.Services.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Journal.Tests.Integration;

[Collection("app")]
public class ReminderTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    private static string NewAddress() => $"me-{Guid.NewGuid():N}@example.com";

    // Test users live in America/Los_Angeles (UTC-8 in January).
    private static DateTime LaTime(int year, int month, int day, int hour, int minute = 0) =>
        new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc).AddHours(8);

    private async Task<int> RunAsync(DateTime utcNow)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Reminders>().RunOnceAsync(utcNow);
    }

    private async Task<(TestApp.User User, string Address)> WithConfirmedEmailAsync()
    {
        var u = await app.NewUserAsync();
        var address = NewAddress();
        (await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address })).EnsureSuccessStatusCode();
        (await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = app.Email.CodeFor(address) })).EnsureSuccessStatusCode();
        return (u, address);
    }

    [Fact]
    public async Task AnAddressIsConfirmedWithACodeAndStoredEncrypted()
    {
        var u = await app.NewUserAsync();
        var address = NewAddress();
        var start = await Json(await u.Client.GetAsync("/api/reminders"));
        Assert.True(start.GetProperty("serverConfigured").GetBoolean());
        Assert.Equal(JsonValueKind.Null, start.GetProperty("email").ValueKind);

        var set = await Json(await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address }));
        Assert.Equal(address, set.GetProperty("email").GetString());
        Assert.False(set.GetProperty("emailVerified").GetBoolean());
        Assert.True(set.GetProperty("codePending").GetBoolean());
        var code = app.Email.CodeFor(address);
        Assert.Matches(@"^\d{6}$", code);

        // Encrypted at rest: neither the address nor the code is in the row.
        var row = await app.WithDb(db => db.Users.AsNoTracking().FirstAsync(x => x.Id == u.UserId));
        Assert.DoesNotContain("example.com", row.ReminderEmailEncrypted);
        Assert.StartsWith("v1.", row.ReminderEmailEncrypted);
        Assert.NotEqual(code, row.ReminderCodeHash);

        var wrong = code == "000000" ? "111111" : "000000";
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = wrong })).StatusCode);
        var ok = await Json(await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = $"{code[..3]} {code[3..]}" }));
        Assert.True(ok.GetProperty("emailVerified").GetBoolean());
        Assert.True(ok.GetProperty("enabled").GetBoolean());
        Assert.Equal(9, ok.GetProperty("hour").GetInt32());
    }

    [Fact]
    public async Task RemindsAtTheChosenHourOnlyWhenYesterdayIsEmptyAndOnlyOnce()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        var before = app.Email.To(address).Count;

        await RunAsync(LaTime(2027, 1, 10, 8, 55));   // before 9 am
        Assert.Equal(before, app.Email.To(address).Count);

        await RunAsync(LaTime(2027, 1, 10, 9, 5));
        var mail = Assert.Single(app.Email.To(address).Skip(before));
        Assert.Contains("Saturday, January 9", mail.Subject);
        Assert.Contains("https://journal.test/day/2027-01-09?edit=1", mail.Text);
        Assert.Contains("https://journal.test/day/2027-01-09?edit=1", mail.Html);
        Assert.StartsWith("https://journal.test/api/reminders/unsubscribe?", mail.UnsubscribeUrl);

        await RunAsync(LaTime(2027, 1, 10, 15));      // later the same day: no second email
        Assert.Single(app.Email.To(address).Skip(before));

        // Written about the 10th → no reminder on the 11th.
        await u.Client.PutAsJsonAsync("/api/entries/2027-01-10", new { content = "secret-reminder-text", baseVersion = 0 });
        await RunAsync(LaTime(2027, 1, 11, 10));
        Assert.Single(app.Email.To(address).Skip(before));

        // A later hour: nothing at 10, reminded at 8 pm. Journal text never goes in the email.
        await u.Client.PutAsJsonAsync("/api/reminders", new { hour = 20 });
        await RunAsync(LaTime(2027, 1, 12, 10));
        Assert.Single(app.Email.To(address).Skip(before));
        await RunAsync(LaTime(2027, 1, 12, 20, 1));
        Assert.Equal(2, app.Email.To(address).Skip(before).Count());
        Assert.All(app.Email.To(address), m => Assert.DoesNotContain("secret-reminder-text", m.Text + m.Html));

        var status = await Json(await u.Client.GetAsync("/api/reminders"));
        Assert.NotEqual(JsonValueKind.Null, status.GetProperty("lastSentAt").ValueKind);
    }

    [Fact]
    public async Task SameDayRemindersAreAboutTodayAndStopOnceItsWritten()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        var set = await Json(await u.Client.PutAsJsonAsync("/api/reminders", new { sameDay = true, hour = 20, minute = 30 }));
        Assert.True(set.GetProperty("sameDay").GetBoolean());
        var before = app.Email.To(address).Count;

        // Yesterday being empty doesn't matter; today is, at 8:30 pm.
        await RunAsync(LaTime(2027, 2, 10, 20, 25));
        Assert.Equal(before, app.Email.To(address).Count);
        await RunAsync(LaTime(2027, 2, 10, 20, 31));
        var mail = Assert.Single(app.Email.To(address).Skip(before));
        Assert.Equal("A reminder to write about today", mail.Subject);
        Assert.Contains("today (Wednesday, February 10)", mail.Text);
        Assert.Contains("https://journal.test/day/2027-02-10?edit=1", mail.Html);
        await RunAsync(LaTime(2027, 2, 10, 22, 0));   // once a day
        Assert.Single(app.Email.To(address).Skip(before));

        // Written in before the time: nothing the next day.
        (await u.Client.PutAsJsonAsync("/api/entries/2027-02-11", new { content = "Wrote early.", baseVersion = 0 })).EnsureSuccessStatusCode();
        await RunAsync(LaTime(2027, 2, 11, 20, 35));
        Assert.Single(app.Email.To(address).Skip(before));

        // Back to next-day reminders: today, already handled, isn't asked about again tomorrow.
        await u.Client.PutAsJsonAsync("/api/reminders", new { sameDay = false });
        await RunAsync(LaTime(2027, 2, 12, 20, 35));
        Assert.Single(app.Email.To(address).Skip(before));
        // The day after, yesterday (empty) is.
        await RunAsync(LaTime(2027, 2, 13, 20, 35));
        Assert.Contains("Friday, February 12", app.Email.To(address)[^1].Subject);
    }

    [Fact]
    public async Task RemindsAtTheMinuteChosen()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        var r = await u.Client.PutAsJsonAsync("/api/reminders", new { hour = 21, minute = 30 });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var status = await Json(await u.Client.GetAsync("/api/reminders"));
        Assert.Equal(21, status.GetProperty("hour").GetInt32());
        Assert.Equal(30, status.GetProperty("minute").GetInt32());

        await RunAsync(LaTime(2027, 1, 20, 21, 25));   // not yet
        Assert.DoesNotContain(app.Email.To(address), m => m.Subject.Contains("reminder"));
        await RunAsync(LaTime(2027, 1, 20, 21, 30));   // on the minute
        Assert.Single(app.Email.To(address), m => m.Subject.Contains("reminder"));

        // The test email says the time to the minute.
        await u.Client.PostAsync("/api/reminders/test", null);
        Assert.Contains(app.Email.To(address), m => m.Text.Contains("9:30 pm"));

        // Changing only the hour keeps the minute.
        await u.Client.PutAsJsonAsync("/api/reminders", new { hour = 7 });
        status = await Json(await u.Client.GetAsync("/api/reminders"));
        Assert.Equal(30, status.GetProperty("minute").GetInt32());
    }

    [Fact]
    public async Task AnEmptiedDayCountsAsNotWritten()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2027-02-01/tags", new { tags = new[] { "only-a-tag" } });
        await RunAsync(LaTime(2027, 2, 2, 9, 30));
        Assert.Contains(app.Email.To(address), m => m.Subject.Contains("Monday, February 1"));
    }

    [Fact]
    public async Task NoRemindersWhenTurnedOffOrForDaysBeforeTheAccount()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        await u.Client.PutAsJsonAsync("/api/reminders", new { enabled = false });
        await RunAsync(LaTime(2027, 3, 2, 10));
        Assert.DoesNotContain(app.Email.To(address), m => m.Subject.Contains("reminder"));

        // Turned back on: yesterday was before the account existed.
        await u.Client.PutAsJsonAsync("/api/reminders", new { enabled = true });
        await app.WithDb(db => db.Users.Where(x => x.Id == u.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, new DateTime(2027, 3, 3, 12, 0, 0, DateTimeKind.Utc))));
        await RunAsync(LaTime(2027, 3, 3, 23));   // yesterday = Mar 2, before it existed: no
        Assert.DoesNotContain(app.Email.To(address), m => m.Subject.Contains("reminder"));
        await RunAsync(LaTime(2027, 3, 4, 10));   // yesterday = Mar 3, the day it was created: remind
        var reminders = app.Email.To(address).Where(m => m.Subject.Contains("reminder")).ToList();
        Assert.Single(reminders);
        Assert.Contains("March 3", reminders[0].Subject);
    }

    [Fact]
    public async Task EnablingNeedsAConfirmedAddress()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/reminders", new { enabled = true })).StatusCode);
        await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = NewAddress() });
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/reminders", new { enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsync("/api/reminders/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/reminders", new { hour = 24 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/reminders", new { minute = 60 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync("/api/reminders", new { minute = -1 })).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("a b@example.com")]
    [InlineData("me@localhost")]
    [InlineData("Name <me@example.com>")]
    public async Task RejectsInvalidAddresses(string address)
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address })).StatusCode);
    }

    [Fact]
    public async Task TooManyWrongCodesNeedsANewCode()
    {
        var u = await app.NewUserAsync();
        var address = NewAddress();
        await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address });
        var code = app.Email.CodeFor(address);
        var wrong = code == "123456" ? "654321" : "123456";
        for (var i = 0; i < RemindersController.MaxCodeAttempts; i++)
            await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = wrong });
        var locked = await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code });
        Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);
        Assert.Contains("new one", (await Json(locked)).GetProperty("message").GetString());

        // Asking again within a minute is refused; after that a fresh code works.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address })).StatusCode);
        await app.WithDb(db => db.Users.Where(x => x.Id == u.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReminderCodeSentAt, DateTime.UtcNow.AddMinutes(-2))));
        (await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address })).EnsureSuccessStatusCode();
        (await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = app.Email.CodeFor(address) })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ExpiredCodesDontWork()
    {
        var u = await app.NewUserAsync();
        var address = NewAddress();
        await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = address });
        await app.WithDb(db => db.Users.Where(x => x.Id == u.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReminderCodeSentAt, DateTime.UtcNow.AddHours(-1))));
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/reminders/email/verify", new { code = app.Email.CodeFor(address) })).StatusCode);
    }

    [Fact]
    public async Task UnsubscribeLinkTurnsRemindersOffWithoutSigningIn()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        await RunAsync(LaTime(2027, 4, 2, 10));
        var link = app.Email.To(address).Last().UnsubscribeUrl!.Replace("https://journal.test", "");
        var anonymous = app.NewClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync(link[..^3] + "abc", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync($"/api/reminders/unsubscribe?u={u.UserId}", null)).StatusCode);
        // Mail apps' one-click unsubscribe posts a form.
        var r = await anonymous.PostAsync(link, new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False((await Json(await u.Client.GetAsync("/api/reminders"))).GetProperty("enabled").GetBoolean());

        // A link for an old address stops working once the address changes.
        await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = NewAddress() });
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync(link, null)).StatusCode);
    }

    [Fact]
    public async Task AFailedSendIsRetriedLater()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        try
        {
            app.Email.Fail = true;
            await RunAsync(LaTime(2027, 5, 2, 9, 0));
            var status = await Json(await u.Client.GetAsync("/api/reminders"));
            Assert.NotEqual(JsonValueKind.Null, status.GetProperty("lastError").ValueKind);
        }
        finally { app.Email.Fail = false; }

        await RunAsync(LaTime(2027, 5, 2, 9, 10));   // too soon to retry
        Assert.DoesNotContain(app.Email.To(address), m => m.Subject.Contains("May 1"));
        await RunAsync(LaTime(2027, 5, 2, 9, 40));
        Assert.Contains(app.Email.To(address), m => m.Subject.Contains("May 1"));
        Assert.Equal(JsonValueKind.Null, (await Json(await u.Client.GetAsync("/api/reminders"))).GetProperty("lastError").ValueKind);
    }

    [Fact]
    public async Task RemovingTheAddressStopsEverything()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        var gone = await Json(await u.Client.DeleteAsync("/api/reminders/email"));
        Assert.Equal(JsonValueKind.Null, gone.GetProperty("email").ValueKind);
        Assert.False(gone.GetProperty("enabled").GetBoolean());
        await RunAsync(LaTime(2027, 6, 2, 10));
        Assert.DoesNotContain(app.Email.To(address), m => m.Subject.Contains("reminder"));
        var row = await app.WithDb(db => db.Users.AsNoTracking().FirstAsync(x => x.Id == u.UserId));
        Assert.Null(row.ReminderEmailEncrypted);
    }

    [Fact]
    public async Task EachPersonSeesOnlyTheirOwnAddress()
    {
        var (_, address) = await WithConfirmedEmailAsync();
        var other = await app.NewUserAsync();
        var theirs = await Json(await other.Client.GetAsync("/api/reminders"));
        Assert.Equal(JsonValueKind.Null, theirs.GetProperty("email").ValueKind);
        Assert.DoesNotContain(address, await (await other.Client.GetAsync("/api/settings")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TestEmailGoesToTheConfirmedAddress()
    {
        var (u, address) = await WithConfirmedEmailAsync();
        var r = await Json(await u.Client.PostAsync("/api/reminders/test", null));
        Assert.Equal(address, r.GetProperty("sentTo").GetString());
        Assert.Contains(app.Email.To(address), m => m.Subject.StartsWith("Test email"));
    }

    [Fact]
    public async Task WithoutAnEmailServerNothingCanBeSetUp()
    {
        var u = await app.NewUserAsync();
        try
        {
            app.Email.IsConfigured = false;
            Assert.False((await Json(await u.Client.GetAsync("/api/reminders"))).GetProperty("serverConfigured").GetBoolean());
            Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsJsonAsync("/api/reminders/email", new { email = NewAddress() })).StatusCode);
            Assert.Equal(0, await RunAsync(DateTime.UtcNow));
        }
        finally { app.Email.IsConfigured = true; }
    }

    [Fact]
    public async Task RemindersNeedSignIn()
    {
        var anonymous = app.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/reminders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/reminders/email", new { email = NewAddress() })).StatusCode);
    }
}
