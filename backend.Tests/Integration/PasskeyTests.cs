using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Journal.Tests.Integration;

/// <summary>
/// Passkeys end to end, as a browser at a proxied HTTPS address uses them:
/// first-time setup, passwordless sign-in, and the clear refusals when the
/// address isn't one the server was told about.
/// </summary>
[Collection("app")]
public class PasskeyTests(TestApp app)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>A client as the browser at <paramref name="origin"/> behind a proxy: the proxy says HTTPS, the browser sends its Origin.</summary>
    private HttpClient BrowserAt(string origin)
    {
        var c = new Uri(origin).Scheme == "https" ? app.NewHttpsClient() : app.NewClient();
        c.DefaultRequestHeaders.Add("Origin", origin);
        c.DefaultRequestHeaders.Add("X-Forwarded-Proto", new Uri(origin).Scheme);
        return c;
    }

    private static async Task<string> RegisterAsync(HttpClient c)
    {
        var name = "pk_" + Guid.NewGuid().ToString("N")[..10];
        var reg = await c.PostAsJsonAsync("/api/auth/register", new { userName = name, password = "correct horse battery" });
        reg.EnsureSuccessStatusCode();
        return (await Json(reg)).GetProperty("userId").GetString()!;
    }

    [Theory]
    [InlineData("https://journal.example.com")]   // e.g. Nginx Proxy Manager
    [InlineData("https://diary.example.net")]     // e.g. a Cloudflare Tunnel
    public async Task APasskeyCanBeCreatedAndUsedToSignInAtEachAddress(string origin)
    {
        var c = BrowserAt(origin);
        var userId = await RegisterAsync(c);
        var begin = await c.PostAsJsonAsync("/api/auth/passkey/register/begin", new { userId });
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var options = await Json(begin);
        Assert.Equal(new Uri(origin).Host, options.GetProperty("rp").GetProperty("id").GetString());

        using var device = new SoftAuthenticator(origin);
        var done = await c.PostAsJsonAsync("/api/auth/passkey/register/complete",
            new { userId, attestationResponseJson = device.Create(options), deviceName = "Phone" });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(10, (await Json(done)).GetProperty("recoveryCodes").GetArrayLength());

        // Later, on the sign-in page: passkey only, no username or password.
        var later = BrowserAt(origin);
        var signin = await Json(await later.PostAsJsonAsync("/api/auth/passkey/signin/begin", new { rememberMe = false }));
        var ok = await later.PostAsJsonAsync("/api/auth/passkey/signin/complete", new { assertionResponseJson = device.Get(signin) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.False(string.IsNullOrEmpty((await Json(ok)).GetProperty("accessToken").GetString()));
    }

    [Fact]
    public async Task APasskeyBelongsToTheAddressItWasMadeAt()
    {
        var c = BrowserAt("https://journal.example.com");
        var userId = await RegisterAsync(c);
        using var device = new SoftAuthenticator("https://journal.example.com");
        var options = await Json(await c.PostAsJsonAsync("/api/auth/passkey/register/begin", new { userId }));
        (await c.PostAsJsonAsync("/api/auth/passkey/register/complete", new { userId, attestationResponseJson = device.Create(options) })).EnsureSuccessStatusCode();

        // The other domain is a different site as far as passkeys go: its options name its own rp id,
        // and an answer made for the first site is refused.
        var other = BrowserAt("https://diary.example.net");
        var signin = await Json(await other.PostAsJsonAsync("/api/auth/passkey/signin/begin", new { rememberMe = false }));
        Assert.Equal("diary.example.net", signin.GetProperty("rpId").GetString());
        var relayed = device.Get(await Json(await c.PostAsJsonAsync("/api/auth/passkey/signin/begin", new { rememberMe = false })));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.PostAsJsonAsync("/api/auth/passkey/signin/complete", new { assertionResponseJson = relayed })).StatusCode);
    }

    [Fact]
    public async Task AnAddressMissingFromAppOriginsGetsAMessageSayingWhatToAdd()
    {
        var c = BrowserAt("https://journal.mydomain.org");
        var userId = await RegisterAsync(c);
        var begin = await c.PostAsJsonAsync("/api/auth/passkey/register/begin", new { userId });
        Assert.Equal(HttpStatusCode.BadRequest, begin.StatusCode);
        var body = await Json(begin);
        Assert.Contains("add https://journal.mydomain.org to APP_ORIGINS", body.GetProperty("message").GetString());
        Assert.True(body.GetProperty("passkeysUnavailable").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/passkey/signin/begin", new { rememberMe = false })).StatusCode);

        // The sign-in pages can tell up front.
        var config = await Json(await app.NewClient().GetAsync("/api/auth/config?origin=https://journal.mydomain.org"));
        Assert.False(config.GetProperty("passkeysAvailable").GetBoolean());
        Assert.Contains("APP_ORIGINS", config.GetProperty("passkeyProblem").GetString());
        var good = await Json(await app.NewClient().GetAsync("/api/auth/config?origin=https://journal.example.com"));
        Assert.True(good.GetProperty("passkeysAvailable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, good.GetProperty("passkeyProblem").ValueKind);
    }

    [Fact]
    public async Task APlainHttpLanAddressExplainsThatPasskeysNeedHttps()
    {
        var config = await Json(await app.NewClient().GetAsync("/api/auth/config?origin=http://192.168.1.20:3014"));
        Assert.False(config.GetProperty("passkeysAvailable").GetBoolean());
        Assert.Contains("HTTPS", config.GetProperty("passkeyProblem").GetString());
    }

    [Fact]
    public async Task WithoutAnOriginHeaderTheForwardedAddressIsUsed()
    {
        // GET requests from the same site often carry no Origin: the proxy's Host and X-Forwarded-Proto say where the page is.
        var c = app.NewClient();
        c.DefaultRequestHeaders.Host = "journal.example.com";
        c.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        var config = await Json(await c.GetAsync("/api/auth/config"));
        Assert.True(config.GetProperty("passkeysAvailable").GetBoolean());
    }
}
