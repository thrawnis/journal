using Journal.Controllers;
using Journal.Services.Email;

namespace Journal.Tests.Unit;

public class ReminderUnitTests
{
    [Theory]
    [InlineData("me@example.com", "me@example.com")]
    [InlineData("  me@example.com ", "me@example.com")]
    [InlineData("first.last+tag@mail.example.co.uk", "first.last+tag@mail.example.co.uk")]
    [InlineData("me@localhost", null)]
    [InlineData("me@", null)]
    [InlineData("me example@x.com", null)]
    [InlineData("Me <me@example.com>", null)]
    [InlineData(null, null)]
    public void NormalizesEmailAddresses(string? input, string? expected) =>
        Assert.Equal(expected, RemindersController.NormalizeEmail(input));

    [Theory]
    [InlineData(0, "12 am")]
    [InlineData(9, "9 am")]
    [InlineData(12, "12 pm")]
    [InlineData(20, "8 pm")]
    public void HourText(int hour, string expected) => Assert.Equal(expected, Reminders.HourText(hour));

    [Fact]
    public void LocalTimeFollowsTheTimeZoneAndDaylightSaving()
    {
        var winter = Reminders.LocalNow(new DateTime(2027, 1, 10, 17, 0, 0, DateTimeKind.Utc), "America/Los_Angeles");
        var summer = Reminders.LocalNow(new DateTime(2027, 7, 10, 17, 0, 0, DateTimeKind.Utc), "America/Los_Angeles");
        Assert.Equal(9, winter.Hour);
        Assert.Equal(10, summer.Hour);
        Assert.Equal(17, Reminders.LocalNow(new DateTime(2027, 1, 10, 17, 0, 0, DateTimeKind.Utc), null).Hour);
        Assert.Equal(17, Reminders.LocalNow(new DateTime(2027, 1, 10, 17, 0, 0, DateTimeKind.Utc), "Not/AZone").Hour);
    }
}
