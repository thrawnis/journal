using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Journal.Auth;
using Journal.Data;
using Journal.Services.Ai;
using Journal.Services.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;

namespace Journal.Tests.Integration;

/// <summary>The real API against a real Postgres (Testcontainers), with a fake AI server.</summary>
public class TestApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
    public FakeAi Ai { get; } = new();
    public FakeEmail Email { get; } = new();
    public FakeTranscriber Transcriber { get; } = new();
    public FakeOidc Oidc { get; } = new();
    public string RegistrationMode { get; set; } = "open";

    public async Task InitializeAsync() => await _db.StartAsync();
    public new async Task DisposeAsync() { await base.DisposeAsync(); await _db.DisposeAsync(); }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", _db.GetConnectionString());
        builder.UseSetting("Jwt:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
        builder.UseSetting("EncryptionKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        builder.UseSetting("Registration:Mode", RegistrationMode);
        builder.UseSetting("RateLimiting:AuthPerMinute", "100000");
        builder.UseSetting("RateLimiting:AiPerMinute", "100000");
        builder.UseSetting("RateLimiting:EmailPerMinute", "100000");
        builder.UseSetting("App:Url", "https://journal.test");
        // Reached through two proxies at different domains (say, Nginx Proxy Manager and a Cloudflare Tunnel), plus a LAN address.
        builder.UseSetting("Oidc:Issuer", FakeOidc.Issuer);
        builder.UseSetting("Oidc:ClientId", FakeOidc.ClientId);
        builder.UseSetting("Oidc:ClientSecret", FakeOidc.ClientSecret);
        builder.UseSetting("Oidc:Name", "Authelia");
        builder.UseSetting("Passkeys:Origins", "https://journal.example.com, https://diary.example.net/, http://192.168.1.20:3014");
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<IAiClient>();
            s.AddSingleton<IAiClient>(Ai);
            s.RemoveAll<ITranscriber>();
            s.AddSingleton<ITranscriber>(Transcriber);
            // Background AI runs are driven by the tests themselves.
            s.AddHttpClient(OidcClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeOidcHandler(Oidc));
            s.RemoveAll<IEmailSender>();
            s.AddSingleton<IEmailSender>(Email);
            var bg = s.Where(d => d.ImplementationType == typeof(AiBackgroundService) || d.ImplementationType == typeof(ReminderService) || d.ImplementationType == typeof(Journal.Services.BackupMonitorService)).ToList();
            foreach (var d in bg) s.Remove(d);
        });
    }

    public T Service<T>(Func<IServiceProvider, T> f)
    {
        using var scope = Services.CreateScope();
        return f(scope.ServiceProvider);
    }

    /// <summary>A second entry for a day, as days could have before they had just one: made on a spare date, then dated by hand.</summary>
    public async Task<string> ExtraEntryAsync(User u, string date, string? content = null)
    {
        var spare = new DateOnly(1850, 1, 1);
        while (await WithDb(db => db.Entries.IgnoreQueryFilters().AnyAsync(e => e.UserId == u.UserId && e.EntryDate == spare))) spare = spare.AddDays(1);
        var r = await u.Client.PostAsJsonAsync("/api/entries", new { period = spare.ToString("yyyy-MM-dd"), content });
        var id = (await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();
        var day = DateOnly.Parse(date);
        await WithDb(db => db.Entries.Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.EntryDate, day).SetProperty(e => e.PeriodEnd, day)));
        return id.ToString();
    }

    public async Task<T> WithDb<T>(Func<AppDbContext, Task<T>> f)
    {
        using var scope = Services.CreateScope();
        return await f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });

    /// <summary>A client that, like a browser on an https page, keeps and sends Secure cookies.</summary>
    public HttpClient NewHttpsClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        HandleCookies = true, AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost"),
    });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _codesUsed = new();

    /// <summary>
    /// A currently valid authenticator code. Each call for the same key gives the
    /// code of a different (still accepted) time step, because a used code can't be reused.
    /// </summary>
    public static string TotpNow(string sharedKey)
    {
        int[] offsets = [0, -1, 1];
        var n = _codesUsed.AddOrUpdate(sharedKey, 0, (_, v) => v + 1);
        var step = (long)(DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds / 30 + offsets[n % offsets.Length];
        return Totp.Code(Totp.FromBase32(sharedKey.Replace(" ", "").ToUpperInvariant()), step);
    }

    public record User(HttpClient Client, string UserName, string Password, string UserId, string TotpKey, string[] RecoveryCodes, string AccessToken);

    private static int _n;

    /// <summary>Registers a user with an authenticator app and returns a signed-in client.</summary>
    public async Task<User> NewUserAsync(string? name = null)
    {
        name ??= $"user{Interlocked.Increment(ref _n)}_{Guid.NewGuid().ToString("N")[..6]}";
        const string password = "correct horse battery";
        var client = NewClient();
        var reg = await client.PostAsJsonAsync("/api/auth/register", new { userName = name, password, timeZoneId = "America/Los_Angeles" });
        reg.EnsureSuccessStatusCode();
        var userId = (await reg.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetString()!;
        var setup = await (await client.PostAsJsonAsync("/api/auth/mfa/totp/setup", new { userId })).Content.ReadFromJsonAsync<JsonElement>();
        var key = setup.GetProperty("sharedKey").GetString()!;
        var enroll = await client.PostAsJsonAsync("/api/auth/mfa/totp/enroll", new { userId, code = TotpNow(key) });
        enroll.EnsureSuccessStatusCode();
        var body = await enroll.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("tokens").GetProperty("accessToken").GetString()!;
        var codes = body.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new User(client, name, password, userId, key, codes, token);
    }

    public static async Task<string> ReauthAsync(User u)
    {
        var r = await u.Client.PostAsJsonAsync("/api/auth/confirm-identity", new { password = u.Password });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reauthToken").GetString()!;
    }
}

[CollectionDefinition("app")]
public class AppCollection : ICollectionFixture<TestApp>;

/// <summary>A pretend OpenAI-compatible server: predictable replies, and it records everything it was sent.</summary>
public class FakeAi : IAiClient
{
    public bool IsConfigured { get; set; } = true;
    public bool EmbeddingsConfigured { get; set; } = true;
    public string? EmbeddingModel => "fake-embed";
    public List<string> Sent { get; } = [];
    public Func<string, string>? AnswerOverride { get; set; }
    /// <summary>When set, summarizing fails with this message (as if the AI server were down).</summary>
    public string? FailSummaries { get; set; }

    /// <summary>The model's context size, as the server would report it (null: unknown).</summary>
    public int? ContextTokens { get; set; }
    /// <summary>When set, a whole-text request longer than this many characters fails as too long for the model.</summary>
    public int? TooLongAbove { get; set; }
    /// <summary>When set, the Ask planner replies with this instead.</summary>
    public string? PlanReply { get; set; }
    public List<string> Plans { get; } = [];
    public int NotesCalls;
    public int CombineCalls;

    public Task<int?> ContextTokensAsync(CancellationToken ct = default) => Task.FromResult(ContextTokens);

    public Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, bool json, CancellationToken ct = default, bool whole = false)
    {
        lock (Sent) Sent.AddRange(messages.Select(m => m.Content));
        var system = messages[0].Content;
        var user = messages[^1].Content;
        if (whole && TooLongAbove is int max && messages.Sum(m => m.Content.Length) > max)
            throw new AiUnavailableException(AiClient.TooLongMessage);
        if (system.Contains("search plan"))
        {
            lock (Plans) Plans.Add(system + "\n" + user);
            if (PlanReply is not null) return Task.FromResult(PlanReply);
            return Task.FromResult(user.Contains("beach") ? "{\"from\":null,\"to\":null,\"keywords\":[\"beach\",\"ocean\"]}" : "{\"keywords\":[]}");
        }
        if (system.Contains("You suggest journaling prompts"))
            return Task.FromResult("{\"prompts\":[\"What made you smile today?\",\"How did the hike go?\",\"What are you looking forward to?\"]}");
        if (system.Contains("You are reading part"))
        {
            Interlocked.Increment(ref NotesCalls);
            var heads = System.Text.RegularExpressions.Regex.Matches(user, @"=== (\S+)").Select(m => $"[{m.Groups[1].Value}] noted").ToList();
            return Task.FromResult(heads.Count == 0 ? "NOTHING RELEVANT" : string.Join("\n", heads));
        }
        if (system.Contains("Combine them into one shorter set"))
        {
            Interlocked.Increment(ref CombineCalls);
            return Task.FromResult(string.Join("\n", System.Text.RegularExpressions.Regex.Matches(user, @"\[[^\]]+\] noted").Select(m => m.Value).Distinct()));
        }
        if (system.Contains("find where each day's entry begins"))
        {
            // "12| Day 2026-03-01" is a heading line; "15| On 2026-03-02 we…" starts a day mid-sentence.
            var days = System.Text.RegularExpressions.Regex.Matches(user, @"^(\d+)\| (Day|On) (\d{4}-\d{2}-\d{2})", System.Text.RegularExpressions.RegexOptions.Multiline)
                .Select(m => $"{{\"line\":{m.Groups[1].Value},\"date\":\"{m.Groups[3].Value}\",\"heading\":{(m.Groups[2].Value == "Day" ? "true" : "false")}}}");
            return Task.FromResult("{\"days\":[" + string.Join(",", days) + "]}");
        }
        if (system.Contains("under broad themes"))
        {
            var filed = new Dictionary<string, string> { ["hiking"] = "outdoors", ["trail snacks"] = "Outdoors", ["budget meeting"] = "work", ["dentist"] = "health", ["sunset"] = "none", ["Alex"] = "person", ["odd one"] = "gardening" };
            return Task.FromResult("{\"themes\":" + JsonSerializer.Serialize(user.Split('\n').Where(filed.ContainsKey).ToDictionary(t => t, t => filed[t])) + "}");
        }
        if (system.Contains("sort the tags"))
        {
            var names = user.Split('\n');
            string List(params string[] known) => string.Join(",", names.Where(known.Contains).Select(n => $"\"{n}\""));
            return Task.FromResult($"{{\"people\":[{List("Sam", "Alex")}],\"places\":[{List("Lisbon", "Paris")}]}}");
        }
        if (system.Contains("organize their private journal") && FailSummaries is not null)
            throw new AiUnavailableException(FailSummaries);
        if (system.Contains("organize their private journal"))
        {
            var entry = user[Math.Max(0, user.IndexOf("\"\"\"", StringComparison.Ordinal))..];
            // Asked what to blur: every sentence that mentions a diagnosis is "health" (a made-up one, which the server drops, too).
            var blur = "";
            if (system.Contains("Blur:"))
            {
                var parts = System.Text.RegularExpressions.Regex.Matches(entry, @"[^.""\n]*diagnosis[^.""\n]*\.")
                    .Select(m => System.Text.Json.JsonSerializer.Serialize(new { quote = m.Value.Trim(), topic = "health" }))
                    .Append(System.Text.Json.JsonSerializer.Serialize(new { quote = "Words that aren't in the entry.", topic = "health" }));
                blur = ",\"blur\":{\"whole\":" + (entry.Contains("all about my health") ? "true" : "false") + ",\"parts\":[" + string.Join(",", parts) + "]}";
            }
            return Task.FromResult("{\"summary\":\"You wrote about your day.\",\"tags\":[\"" + ThemeReply + "\",\"daily life\",\"Sam\"],\"people\":[\"Sam\"],\"places\":["
                + (entry.Contains("Lisbon") ? "\"Lisbon\"" : "") + "]" + blur + "}");
        }
        var dates = System.Text.RegularExpressions.Regex.Matches(user, @"(?:=== |\[)(\d{4}-\d{2}-\d{2})").Select(m => m.Groups[1].Value).ToList();
        return Task.FromResult(AnswerOverride?.Invoke(user) ?? (dates.Count == 0 ? "I couldn't find that in your journal." : $"You went to the beach [{dates[0]}]."));
    }

    public Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        lock (Sent) Sent.AddRange(texts);
        // Tiny bag-of-words vectors: shared words → similar vectors.
        string[] vocab = ["beach", "ocean", "work", "meeting", "sam", "run", "coffee", "rain"];
        return Task.FromResult(texts.Select(t => vocab.Select(w => t.Contains(w, StringComparison.OrdinalIgnoreCase) ? 1f : 0f).Append(0.01f).ToArray()).ToArray());
    }

    /// <summary>The first topic every entry is tagged with.</summary>
    public string ThemeReply { get; set; } = "family";
    public void Clear() { lock (Sent) Sent.Clear(); }
    public bool SawText(string s) { lock (Sent) return Sent.Any(x => x.Contains(s, StringComparison.Ordinal)); }
}

/// <summary>A pretend mail server: records what would have been sent, or fails on request.</summary>
public class FakeEmail : IEmailSender
{
    public bool IsConfigured { get; set; } = true;
    public bool Fail { get; set; }
    private readonly List<EmailMessage> _sent = [];

    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("SMTP is down");
        lock (_sent) _sent.Add(message);
        return Task.CompletedTask;
    }

    public List<EmailMessage> To(string address) { lock (_sent) return _sent.Where(m => m.To == address).ToList(); }

    /// <summary>The 6-digit code in the newest confirmation email to this address.</summary>
    public string CodeFor(string address) =>
        System.Text.RegularExpressions.Regex.Match(To(address).Last(m => m.Subject.Contains("confirmation code")).Text, @"\b\d{6}\b").Value;
}

/// <summary>A pretend Authelia: discovery, keys, and a token endpoint that signs ID tokens with whatever the test sets.</summary>
public class FakeOidc
{
    public const string Issuer = "https://auth.test", ClientId = "journal", ClientSecret = "s3cret pass/word";
    public readonly System.Security.Cryptography.RSA Rsa = System.Security.Cryptography.RSA.Create(2048);
    public string KeyId { get; } = "key-1";
    // What the next ID token says.
    public string Subject { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string[] Amr { get; set; } = ["pwd", "otp", "mfa"];
    public string? PreferredUsername { get; set; } = "alice";
    public string? Audience { get; set; }
    /// <summary>The PKCE challenge the authorize URL sent: the code exchange must prove it.</summary>
    public string Challenge { get; set; } = "";
    public List<Dictionary<string, string>> TokenRequests { get; } = [];

    public string Jwks()
    {
        var p = Rsa.ExportParameters(false);
        static string B(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return JsonSerializer.Serialize(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = KeyId, n = B(p.Modulus!), e = B(p.Exponent!) } } });
    }

    public string IdToken()
    {
        var claims = new Dictionary<string, object> { ["sub"] = Subject, ["nonce"] = Nonce, ["amr"] = Amr };
        if (PreferredUsername is not null) claims["preferred_username"] = PreferredUsername;
        return new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
        {
            Issuer = Issuer, Audience = Audience ?? ClientId, Claims = claims, IssuedAt = DateTime.UtcNow, Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(
                new Microsoft.IdentityModel.Tokens.RsaSecurityKey(Rsa) { KeyId = KeyId }, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256),
        });
    }
}

public class FakeOidcHandler(FakeOidc idp) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        static HttpResponseMessage Json(string body, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        var url = request.RequestUri!.ToString();
        if (url == FakeOidc.Issuer + "/.well-known/openid-configuration")
            return Json(JsonSerializer.Serialize(new
            {
                issuer = FakeOidc.Issuer, authorization_endpoint = FakeOidc.Issuer + "/api/oidc/authorization",
                token_endpoint = FakeOidc.Issuer + "/api/oidc/token", jwks_uri = FakeOidc.Issuer + "/jwks.json",
            }));
        if (url == FakeOidc.Issuer + "/jwks.json") return Json(idp.Jwks());
        if (url == FakeOidc.Issuer + "/api/oidc/token")
        {
            var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(kv => kv.Split('='))
                .ToDictionary(kv => Uri.UnescapeDataString(kv[0]), kv => Uri.UnescapeDataString(kv[1].Replace('+', ' ')));
            lock (idp.TokenRequests) idp.TokenRequests.Add(form);
            var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(FakeOidc.ClientId)}:{Uri.EscapeDataString(FakeOidc.ClientSecret)}"));
            if (request.Headers.Authorization?.ToString() != "Basic " + basic) return Json("{\"error\":\"invalid_client\"}", System.Net.HttpStatusCode.Unauthorized);
            if (OidcClient.Challenge(form.GetValueOrDefault("code_verifier") ?? "") != idp.Challenge) return Json("{\"error\":\"invalid_grant\"}", System.Net.HttpStatusCode.BadRequest);
            return Json(JsonSerializer.Serialize(new { access_token = "at", token_type = "bearer", id_token = idp.IdToken() }));
        }
        return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
    }
}

/// <summary>Speech to text in tests: answers with <see cref="Text"/> and remembers what it was sent.</summary>
public class FakeTranscriber : ITranscriber
{
    public bool IsConfigured { get; set; } = true;
    public string Text { get; set; } = "words from the recording";
    public int Calls;
    public Task<string> TranscribeAsync(byte[] audio, string contentType, CancellationToken ct = default)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(Text);
    }
}
