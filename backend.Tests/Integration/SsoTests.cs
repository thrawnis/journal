using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;

namespace Journal.Tests.Integration;

/// <summary>Single sign-on through an OpenID Connect provider (a fake Authelia that signs real ID tokens).</summary>
[Collection("app")]
public class SsoTests(TestApp app)
{
    private const string Origin = "https://journal.example.com";
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static HttpRequestMessage Post(string url, object body) => new(HttpMethod.Post, url)
    {
        Content = JsonContent.Create(body), Headers = { { "Origin", Origin } },
    };

    private static HttpRequestMessage WithCookie(HttpMethod method, string url, string cookie) => new(method, url) { Headers = { { "Cookie", cookie } } };

    /// <summary>Starts a sign-in or link, has the provider sign in <paramref name="subject"/>, and comes back. Returns the finish response.</summary>
    private async Task<HttpResponseMessage> RoundTripAsync(HttpClient client, string start, object body, string subject, string[]? amr = null,
        Action<FakeOidc, string, string>? beforeCallback = null)
    {
        var begin = await client.SendAsync(Post(start, body));
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        // The flow cookie is Secure (the address is https), so carry it by hand over the test's plain-http client.
        var setCookie = Assert.Single(begin.Headers.GetValues("Set-Cookie"), c => c.StartsWith("journal_sso="));
        Assert.Contains("samesite=lax", setCookie.ToLowerInvariant());
        Assert.Contains("path=/api/auth/sso", setCookie.ToLowerInvariant());
        var cookie = setCookie.Split(';')[0];
        var url = new Uri((await Json(begin)).GetProperty("url").GetString()!);
        Assert.StartsWith(FakeOidc.Issuer + "/api/oidc/authorization?", url.ToString());
        var q = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(FakeOidc.ClientId, q["client_id"]);
        Assert.Equal(Origin + "/api/auth/sso/callback", q["redirect_uri"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("code", q["response_type"]);
        app.Oidc.Subject = subject;
        app.Oidc.Nonce = q["nonce"]!;
        app.Oidc.Challenge = q["code_challenge"]!;
        app.Oidc.Amr = amr ?? ["pwd", "otp", "mfa"];
        var state = q["state"]!;
        beforeCallback?.Invoke(app.Oidc, state, q["nonce"]!);

        var back = await client.SendAsync(WithCookie(HttpMethod.Get, $"/api/auth/sso/callback?code=abc&state={Uri.EscapeDataString(state)}", cookie));
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Equal(Origin + "/sso", back.Headers.Location!.ToString());
        return await client.SendAsync(WithCookie(HttpMethod.Post, "/api/auth/sso/finish", cookie));
    }

    private async Task<string> LinkAsync(TestApp.User u, string? subject = null)
    {
        subject ??= Guid.NewGuid().ToString();
        var r = await RoundTripAsync(u.Client, "/api/auth/sso/link", new { reauthToken = await TestApp.ReauthAsync(u) }, subject);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("link", (await Json(r)).GetProperty("mode").GetString());
        return subject;
    }

    [Fact]
    public async Task TheSignInPageIsToldSsoIsAvailable()
    {
        var c = await Json(await app.NewClient().GetAsync("/api/auth/config"));
        Assert.Equal("Authelia", c.GetProperty("sso").GetProperty("name").GetString());
    }

    [Fact]
    public async Task ALinkedAccountSignsInWithoutTheJournalsOwnSecondFactor()
    {
        var u = await app.NewUserAsync();
        var subject = await LinkAsync(u);
        var listed = await Json(await u.Client.GetAsync("/api/auth/sso"));
        Assert.True(listed.GetProperty("configured").GetBoolean());
        var link = Assert.Single(listed.GetProperty("links").EnumerateArray());
        Assert.Equal("alice", link.GetProperty("name").GetString());
        // The name is encrypted at rest.
        var row = await app.WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(db.SsoLogins, l => l.UserId == u.UserId));
        Assert.DoesNotContain("alice", row.NameEncrypted);

        var browser = app.NewClient();
        var r = await RoundTripAsync(browser, "/api/auth/sso/begin", new { rememberMe = true }, subject);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal("signin", body.GetProperty("mode").GetString());
        Assert.Equal(u.UserName, body.GetProperty("tokens").GetProperty("userName").GetString());
        // A real session: the access token works.
        var signedIn = app.NewClient();
        signedIn.DefaultRequestHeaders.Authorization = new("Bearer", body.GetProperty("tokens").GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await signedIn.GetAsync("/api/auth/sso")).StatusCode);
        // The client secret went in the Basic header, never the form.
        Assert.All(app.Oidc.TokenRequests, f => Assert.False(f.ContainsKey("client_secret")));
    }

    [Fact]
    public async Task AnAccountThatIsntLinkedIsntSignedInAndMakesNoAccount()
    {
        var before = await app.WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.Users));
        var r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal("unlinked", body.GetProperty("mode").GetString());
        Assert.Equal("Authelia", body.GetProperty("provider").GetString());
        Assert.Equal("alice", body.GetProperty("account").GetString());
        Assert.False(body.TryGetProperty("tokens", out _));
        Assert.DoesNotContain(r.Headers.GetValues("Set-Cookie"), c => c.StartsWith("journal_refresh="));
        Assert.Equal(before, await app.WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.Users)));
    }

    /// <summary>Signs in at the provider with an account nobody connected; returns the cookie that remembers it.</summary>
    private async Task<string> UnlinkedAsync(string subject)
    {
        var r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, subject);
        Assert.Equal("unlinked", (await Json(r)).GetProperty("mode").GetString());
        var set = Assert.Single(r.Headers.GetValues("Set-Cookie"), c => c.StartsWith("journal_sso_pending="));
        Assert.Contains("httponly", set.ToLowerInvariant());
        return set.Split(';')[0];
    }

    private static Task<HttpResponseMessage> LinkPendingAsync(HttpClient c, string cookie) =>
        c.SendAsync(WithCookie(HttpMethod.Post, "/api/auth/sso/pending/link", cookie));

    [Fact]
    public async Task AfterLoggingInTheUnlinkedAccountCanBeConnectedOnce()
    {
        var subject = Guid.NewGuid().ToString();
        var cookie = await UnlinkedAsync(subject);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LinkPendingAsync(app.NewClient(), cookie)).StatusCode);

        var u = await app.NewUserAsync();   // makes an account and signs in, since the provider sign-in
        Assert.Empty((await Json(await u.Client.GetAsync("/api/auth/sso"))).GetProperty("links").EnumerateArray());   // nothing by itself
        Assert.Equal(HttpStatusCode.NoContent, (await LinkPendingAsync(u.Client, cookie)).StatusCode);
        Assert.Equal("expired", (await Json(await LinkPendingAsync(u.Client, cookie))).GetProperty("code").GetString());

        var r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, subject);
        Assert.Equal(u.UserName, (await Json(r)).GetProperty("tokens").GetProperty("userName").GetString());
    }

    [Fact]
    public async Task AnOlderOrSsoSignInCantConnectTheUnlinkedAccount()
    {
        var u = await app.NewUserAsync();   // signed in before the provider sign-in: needs the check in Settings instead
        var linked = await LinkAsync(u);
        var cookie = await UnlinkedAsync(Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkPendingAsync(u.Client, cookie)).StatusCode);

        var sso = await Json(await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, linked));
        var viaSso = app.NewClient();
        viaSso.DefaultRequestHeaders.Authorization = new("Bearer", sso.GetProperty("tokens").GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkPendingAsync(viaSso, cookie)).StatusCode);
        Assert.Single((await Json(await u.Client.GetAsync("/api/auth/sso"))).GetProperty("links").EnumerateArray());
    }

    [Fact]
    public async Task SayingNoForgetsTheUnlinkedAccountAndATakenOneIsRefused()
    {
        var cookie = await UnlinkedAsync(Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await app.NewClient().SendAsync(WithCookie(HttpMethod.Post, "/api/auth/sso/pending/forget", cookie))).StatusCode);
        var u = await app.NewUserAsync();
        Assert.Equal("expired", (await Json(await LinkPendingAsync(u.Client, cookie))).GetProperty("code").GetString());

        // Connected to someone else in the meantime.
        var subject = Guid.NewGuid().ToString();
        cookie = await UnlinkedAsync(subject);
        await LinkAsync(await app.NewUserAsync(), subject);
        var late = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await LinkPendingAsync(late.Client, cookie)).StatusCode);
    }

    [Fact]
    public async Task APasswordOnlySignInAtTheProviderIsRefused()
    {
        var u = await app.NewUserAsync();
        var subject = await LinkAsync(u);
        var r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, subject, amr: ["pwd"]);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("no_mfa", (await Json(r)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task ForgedOrMismatchedAnswersAreRefused()
    {
        var u = await app.NewUserAsync();
        var subject = await LinkAsync(u);

        // An ID token for another sign-in (wrong nonce).
        var r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, subject,
            beforeCallback: (idp, _, _) => idp.Nonce = "someone-elses");
        Assert.Equal("failed", (await Json(r)).GetProperty("code").GetString());

        // An ID token meant for another client.
        r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, subject,
            beforeCallback: (idp, _, _) => idp.Audience = "another-app");
        app.Oidc.Audience = null;
        Assert.Equal("failed", (await Json(r)).GetProperty("code").GetString());

        // A wrong state leaves the sign-in unfinished; a callback without the browser's cookie goes nowhere.
        var browser = app.NewClient();
        var begun = await browser.SendAsync(Post("/api/auth/sso/begin", new { rememberMe = false }));
        var cookie = begun.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("journal_sso=")).Split(';')[0];
        var back = await browser.SendAsync(WithCookie(HttpMethod.Get, "/api/auth/sso/callback?code=abc&state=wrong", cookie));
        Assert.Equal(Origin + "/sso?expired=1", back.Headers.Location!.ToString());
        Assert.Equal("expired", (await Json(await browser.SendAsync(WithCookie(HttpMethod.Post, "/api/auth/sso/finish", cookie)))).GetProperty("code").GetString());
        Assert.EndsWith("/sso?expired=1", (await app.NewClient().GetAsync("/api/auth/sso/callback?code=abc&state=x")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task LinkingNeedsAFreshIdentityCheckAndAKnownAddress()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.SendAsync(Post("/api/auth/sso/link", new { reauthToken = "made-up" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().SendAsync(Post("/api/auth/sso/link", new { reauthToken = "x" }))).StatusCode);
        // Started from an address that isn't in APP_ORIGINS.
        var r = await u.Client.PostAsJsonAsync("/api/auth/sso/begin", new { rememberMe = false });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("APP_ORIGINS", (await Json(r)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task AProviderAccountLinksToOneJournalAccountOnly()
    {
        var a = await app.NewUserAsync();
        var b = await app.NewUserAsync();
        var subject = await LinkAsync(a);
        var r = await RoundTripAsync(b.Client, "/api/auth/sso/link", new { reauthToken = await TestApp.ReauthAsync(b) }, subject);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("taken", (await Json(r)).GetProperty("code").GetString());
        Assert.Empty((await Json(await b.Client.GetAsync("/api/auth/sso"))).GetProperty("links").EnumerateArray());
    }

    [Fact]
    public async Task DisconnectingStopsSsoSignInAndOnlyTheOwnerCanDoIt()
    {
        var u = await app.NewUserAsync();
        var other = await app.NewUserAsync();
        var subject = await LinkAsync(u);
        var id = (await Json(await u.Client.GetAsync("/api/auth/sso"))).GetProperty("links")[0].GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsJsonAsync($"/api/auth/sso/{id}/remove", new { reauthToken = await TestApp.ReauthAsync(other) })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await u.Client.PostAsJsonAsync($"/api/auth/sso/{id}/remove", new { reauthToken = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await u.Client.PostAsJsonAsync($"/api/auth/sso/{id}/remove", new { reauthToken = await TestApp.ReauthAsync(u) })).StatusCode);

        var r = await RoundTripAsync(app.NewClient(), "/api/auth/sso/begin", new { rememberMe = false }, subject);
        Assert.Equal("unlinked", (await Json(r)).GetProperty("mode").GetString());
    }
}
