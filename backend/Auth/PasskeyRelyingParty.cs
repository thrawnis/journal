using Fido2NetLib;

namespace Journal.Auth;

/// <summary>
/// Thrown when someone uses passkeys at an address the server wasn't told
/// about. The message says what the server's owner has to change.
/// </summary>
public class PasskeyOriginException(string message) : Exception(message);

/// <summary>
/// Which site ("relying party") a passkey belongs to, worked out for each
/// request from the address the browser is on, as long as that address is in
/// APP_ORIGINS. Each allowed address gets its own relying party (its host
/// name, or PASSKEY_RP_ID when the host is that domain or under it), so the
/// same server can be reached through, say, Nginx Proxy Manager at one domain
/// and a Cloudflare Tunnel at another, with passkeys working at both.
///
/// Addresses not in APP_ORIGINS are refused with a message naming the exact
/// address to add: WebAuthn's protection against look-alike sites relies on
/// the server only accepting its own addresses.
/// </summary>
public class PasskeyRelyingParty
{
    private readonly HashSet<string> _origins;
    private readonly string? _rpId;
    private readonly string _name;

    public PasskeyRelyingParty(IConfiguration config)
    {
        _origins = (config["Passkeys:Origins"] ?? config["Fido2:Origin"] ?? "http://localhost:3000")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalize).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rpId = (config["Passkeys:RpId"] ?? config["Fido2:Domain"])?.Trim().Trim('.').ToLowerInvariant();
        _rpId = string.IsNullOrEmpty(rpId) ? null : rpId;
        _name = config["App:Name"] ?? "Journal";
    }

    public IReadOnlyCollection<string> Origins => _origins;

    /// <summary>scheme://host[:port], lower-case, without a default port or trailing slash; null if it isn't a web address.</summary>
    public static string? Normalize(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        if (!Uri.TryCreate(origin.Trim().TrimEnd('/'), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        return $"{u.Scheme}://{u.Authority}".ToLowerInvariant();
    }

    /// <summary>The address the browser is on: its Origin header, else the address the request came in on (after the proxy's forwarded headers).</summary>
    public static string? RequestOrigin(HttpRequest request) =>
        Normalize(request.Headers.Origin.FirstOrDefault()) ?? Normalize($"{request.Scheme}://{request.Host}");

    /// <summary>The relying party for this address, or why passkeys can't work there.</summary>
    public (string origin, string rpId)? Resolve(string? origin, out string? problem)
    {
        problem = null;
        var o = Normalize(origin);
        if (o is null) { problem = "Passkeys couldn't tell which address this page was opened at."; return null; }
        var uri = new Uri(o);
        if (!_origins.Contains(o))
        {
            problem = $"Passkeys aren't set up for {o}. The server's owner needs to add {o} to APP_ORIGINS in .env "
                    + "(several addresses can be listed, separated by commas) and run ./rebuild.sh.";
            return null;
        }
        if (uri.Scheme != "https" && !IsLocalhost(uri.Host))
        {
            problem = $"Passkeys only work over HTTPS. Open this journal at its https:// address instead of {o}.";
            return null;
        }
        if (System.Net.IPAddress.TryParse(uri.Host.Trim('[', ']'), out _))
        {
            problem = $"Passkeys don't work at an IP address ({uri.Host}). Open this journal at its domain name.";
            return null;
        }
        var host = uri.Host;
        var rpId = _rpId is not null && (host == _rpId || host.EndsWith("." + _rpId, StringComparison.Ordinal)) ? _rpId : host;
        return (o, rpId);
    }

    private static bool IsLocalhost(string host) => host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal);

    /// <summary>A Fido2 checker for this request's address. Throws <see cref="PasskeyOriginException"/> with a fix when passkeys can't work there.</summary>
    public IFido2 For(HttpRequest request)
    {
        var rp = Resolve(RequestOrigin(request), out var problem) ?? throw new PasskeyOriginException(problem!);
        return new Fido2(new Fido2Configuration
        {
            RPID = rp.rpId, RPName = _name, Origins = new HashSet<string> { rp.origin }, TimestampDriftTolerance = 300_000,
        });
    }
}

/// <summary>Turns <see cref="PasskeyOriginException"/> into a 400 whose message tells the owner what to fix, and logs it.</summary>
public class PasskeyOriginFilter(ILogger<PasskeyOriginFilter> log) : Microsoft.AspNetCore.Mvc.Filters.IExceptionFilter
{
    public void OnException(Microsoft.AspNetCore.Mvc.Filters.ExceptionContext context)
    {
        if (context.Exception is not PasskeyOriginException ex) return;
        log.LogWarning("Passkeys refused: {Problem}", ex.Message);
        context.Result = new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(new { message = ex.Message, passkeysUnavailable = true });
        context.ExceptionHandled = true;
    }
}
