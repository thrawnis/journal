using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Journal.Auth;

/// <summary>Single sign-on (OpenID Connect), configured only in .env (OIDC_*). Off unless the issuer, client id and secret are set.</summary>
public class OidcOptions
{
    /// <summary>The provider's issuer, e.g. https://auth.example.com (Authelia); discovery is at {issuer}/.well-known/openid-configuration.</summary>
    public string? Issuer { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    /// <summary>What the app calls the provider, in Settings and messages ("Connect {Name}").</summary>
    public string Name { get; set; } = "single sign-on";
    /// <summary>Refuse sign-ins where the provider reports only one factor (its "amr" claim). The journal asks for no second factor of its own after SSO.</summary>
    public bool RequireMfa { get; set; } = true;
    public string Scopes { get; set; } = "openid profile email";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Issuer) && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>Why a sign-in through the provider didn't work; <see cref="Exception.Message"/> is safe to show.</summary>
public class OidcException(string message) : Exception(message);

/// <summary>Who the provider says signed in: its subject (stable id), a name to show, and the factors it checked.</summary>
public record OidcIdentity(string Issuer, string Subject, string? Name, IReadOnlyList<string> Amr);

/// <summary>
/// The authorization-code flow with PKCE, by hand: discovery, the authorize URL, the code exchange (client_secret_basic)
/// and the ID token's checks (signature from the provider's JWKS, issuer, audience, lifetime, nonce).
/// </summary>
public class OidcClient(IHttpClientFactory http, IOptions<OidcOptions> options, ILogger<OidcClient> log)
{
    public const string HttpClientName = "oidc";
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);
    private readonly OidcOptions _o = options.Value;
    private Discovery? _discovery;
    private DateTime _discoveredAt;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public OidcOptions Options => _o;

    public record Discovery(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string? UserinfoEndpoint, JsonWebKeySet Keys);

    /// <summary>Random, URL-safe.</summary>
    public static string NewSecret(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <param name="refresh">Fetch again even if cached (the provider may have rotated its signing keys).</param>
    public async Task<Discovery> DiscoverAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && _discovery is { } d && DateTime.UtcNow - _discoveredAt < CacheFor) return d;
        await _lock.WaitAsync(ct);
        try
        {
            if (!refresh && _discovery is { } again && DateTime.UtcNow - _discoveredAt < CacheFor) return again;
            using var client = http.CreateClient(HttpClientName);
            var issuer = _o.Issuer!.TrimEnd('/');
            var doc = await GetJsonAsync(client, issuer + "/.well-known/openid-configuration", ct);
            string Req(string name) => doc.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!
                : throw new OidcException($"The sign-in provider's settings don't include {name}.");
            var reportedIssuer = Req("issuer");
            if (reportedIssuer.TrimEnd('/') != issuer)
                throw new OidcException($"The sign-in provider calls itself {reportedIssuer}, not {_o.Issuer}. Check OIDC_ISSUER.");
            var jwks = await client.GetStringAsync(Req("jwks_uri"), ct);
            var found = new Discovery(reportedIssuer, Req("authorization_endpoint"), Req("token_endpoint"),
                doc.TryGetProperty("userinfo_endpoint", out var ui) && ui.ValueKind == JsonValueKind.String ? ui.GetString() : null,
                new JsonWebKeySet(jwks));
            _discovery = found;
            _discoveredAt = DateTime.UtcNow;
            return found;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or ArgumentException)
        {
            log.LogWarning(ex, "OIDC discovery failed");
            throw new OidcException("The sign-in provider couldn't be reached. Try again, or sign in with your password.");
        }
        finally { _lock.Release(); }
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var r = await client.GetAsync(url, ct);
        r.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct)).RootElement.Clone();
    }

    public async Task<string> AuthorizeUrlAsync(string redirectUri, string state, string nonce, string verifier, CancellationToken ct = default)
    {
        var d = await DiscoverAsync(ct: ct);
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = _o.ClientId!,
            ["redirect_uri"] = redirectUri,
            ["scope"] = _o.Scopes,
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = Challenge(verifier),
            ["code_challenge_method"] = "S256",
        };
        var sep = d.AuthorizationEndpoint.Contains('?') ? "&" : "?";
        return d.AuthorizationEndpoint + sep + string.Join("&", q.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    /// <summary>Exchanges the code for tokens and checks the ID token. Throws <see cref="OidcException"/> with a message to show.</summary>
    public async Task<OidcIdentity> SignInAsync(string code, string redirectUri, string verifier, string nonce, CancellationToken ct = default)
    {
        var d = await DiscoverAsync(ct: ct);
        using var client = http.CreateClient(HttpClientName);
        using var req = new HttpRequestMessage(HttpMethod.Post, d.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = verifier,
            }),
        };
        // client_secret_basic: both parts form-encoded first (RFC 6749 §2.3.1).
        var basic = $"{Uri.EscapeDataString(_o.ClientId!)}:{Uri.EscapeDataString(_o.ClientSecret!)}";
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(basic)));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        string idToken, accessToken;
        try
        {
            using var r = await client.SendAsync(req, ct);
            var body = await r.Content.ReadAsStringAsync(ct);
            if (!r.IsSuccessStatusCode)
            {
                log.LogWarning("OIDC token exchange failed: {Status} {Body}", (int)r.StatusCode, body.Length > 300 ? body[..300] : body);
                throw new OidcException("The sign-in provider didn't accept this sign-in. Check OIDC_CLIENT_ID and OIDC_CLIENT_SECRET, and that this address is one of the client's redirect URIs.");
            }
            var json = JsonDocument.Parse(body).RootElement;
            idToken = json.TryGetProperty("id_token", out var t) ? t.GetString() ?? "" : "";
            accessToken = json.TryGetProperty("access_token", out var a) ? a.GetString() ?? "" : "";
            if (idToken.Length == 0) throw new OidcException("The sign-in provider didn't send an ID token. Is \"openid\" among the client's scopes?");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            log.LogWarning(ex, "OIDC token exchange failed");
            throw new OidcException("The sign-in provider couldn't be reached. Try again, or sign in with your password.");
        }

        var jwt = await ValidateAsync(idToken, d, ct);
        if (!jwt.TryGetPayloadValue<string>("nonce", out var n) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(n), Encoding.UTF8.GetBytes(nonce)))
            throw new OidcException("This sign-in didn't match the one started here. Try again.");
        var amr = jwt.TryGetPayloadValue<List<string>>("amr", out var list) ? list
            : jwt.TryGetPayloadValue<string>("amr", out var one) ? [one] : [];
        var name = Claim(jwt, "preferred_username") ?? Claim(jwt, "email") ?? Claim(jwt, "name");
        if (name is null && accessToken.Length > 0 && d.UserinfoEndpoint is not null) name = await UserinfoNameAsync(client, d.UserinfoEndpoint, accessToken, ct);
        return new OidcIdentity(d.Issuer, jwt.Subject, name, amr);
    }

    private async Task<JsonWebToken> ValidateAsync(string idToken, Discovery d, CancellationToken ct)
    {
        var handler = new JsonWebTokenHandler();
        TokenValidationParameters Params(Discovery x) => new()
        {
            ValidIssuer = x.Issuer,
            ValidAudience = _o.ClientId,
            IssuerSigningKeys = x.Keys.GetSigningKeys(),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            RequireSignedTokens = true,
            RequireExpirationTime = true,
        };
        var result = await handler.ValidateTokenAsync(idToken, Params(d));
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
            result = await handler.ValidateTokenAsync(idToken, Params(await DiscoverAsync(refresh: true, ct)));   // keys rotated
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt || string.IsNullOrEmpty(jwt.Subject))
        {
            log.LogWarning(result.Exception, "OIDC ID token rejected");
            throw new OidcException("The sign-in provider's answer couldn't be verified. Check OIDC_ISSUER and OIDC_CLIENT_ID, and that the server's clock is right.");
        }
        return jwt;
    }

    private static string? Claim(JsonWebToken jwt, string name) =>
        jwt.TryGetPayloadValue<string>(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private async Task<string?> UserinfoNameAsync(HttpClient client, string url, string accessToken, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var r = await client.SendAsync(req, ct);
            if (!r.IsSuccessStatusCode) return null;
            var json = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct)).RootElement;
            foreach (var k in new[] { "preferred_username", "email", "name" })
                if (json.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())) return v.GetString()!.Trim();
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return null; }   // the name is only for show
    }

    /// <summary>
    /// Whether the provider checked more than a password: "mfa" in amr (Authelia adds it for two factors), or two
    /// different kinds of factor (RFC 8176: a password plus a one-time code, a security key, …).
    /// </summary>
    public static bool HadSecondFactor(IReadOnlyList<string> amr)
    {
        if (amr.Contains("mfa", StringComparer.OrdinalIgnoreCase)) return true;
        string[] knowledge = ["pwd", "pin", "kba"], possession = ["otp", "hwk", "swk", "sms", "tel", "pop", "sc"], inherence = ["fpt", "face", "iris", "retina", "vbm", "bio"];
        var kinds = new[] { knowledge, possession, inherence }.Count(k => amr.Any(a => k.Contains(a, StringComparer.OrdinalIgnoreCase)));
        return kinds >= 2;
    }
}
