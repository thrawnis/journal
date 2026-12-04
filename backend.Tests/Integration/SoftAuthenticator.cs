using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Journal.Tests.Integration;

/// <summary>
/// A software passkey (like a phone or security key), for tests. It answers
/// the server's WebAuthn options the way a browser at <see cref="Origin"/>
/// would, and like a browser it refuses options for a site (rp id) that the
/// page's address doesn't belong to.
/// </summary>
public sealed class SoftAuthenticator(string origin) : IDisposable
{
    public string Origin { get; } = origin;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _credentialId = RandomNumberGenerator.GetBytes(16);
    private byte[] _userHandle = [];
    private string _rpId = "";
    private uint _counter;

    public void Dispose() => _key.Dispose();

    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] FromB64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    private string Host => new Uri(Origin).Host;

    /// <summary>What a browser checks: the rp id must be the page's host or a domain it's under.</summary>
    private void CheckRpId(string rpId)
    {
        if (Host != rpId && !Host.EndsWith("." + rpId, StringComparison.Ordinal))
            throw new InvalidOperationException($"SecurityError: rp id {rpId} doesn't match {Host}");
    }

    private byte[] ClientData(string type, string challenge) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    {
        type, challenge, origin = Origin, crossOrigin = false,
    }));

    /// <summary>navigator.credentials.create(): the attestation JSON the app sends to the server.</summary>
    public string Create(JsonElement options)
    {
        _rpId = options.GetProperty("rp").GetProperty("id").GetString()!;
        CheckRpId(_rpId);
        _userHandle = FromB64Url(options.GetProperty("user").GetProperty("id").GetString()!);
        var clientData = ClientData("webauthn.create", options.GetProperty("challenge").GetString()!);

        var p = _key.ExportParameters(false);
        var cose = new CborWriter(CborConformanceMode.Lax);
        cose.WriteStartMap(5);
        cose.WriteInt32(1); cose.WriteInt32(2);      // kty: EC2
        cose.WriteInt32(3); cose.WriteInt32(-7);     // alg: ES256
        cose.WriteInt32(-1); cose.WriteInt32(1);     // crv: P-256
        cose.WriteInt32(-2); cose.WriteByteString(p.Q.X!);
        cose.WriteInt32(-3); cose.WriteByteString(p.Q.Y!);
        cose.WriteEndMap();

        var authData = new List<byte>();
        authData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(_rpId)));
        authData.Add(0x01 | 0x04 | 0x40);           // user present, user verified, credential data included
        authData.AddRange(BigEndian(_counter));
        authData.AddRange(new byte[16]);             // AAGUID
        authData.Add((byte)(_credentialId.Length >> 8)); authData.Add((byte)_credentialId.Length);
        authData.AddRange(_credentialId);
        authData.AddRange(cose.Encode());

        var att = new CborWriter(CborConformanceMode.Lax);
        att.WriteStartMap(3);
        att.WriteTextString("fmt"); att.WriteTextString("none");
        att.WriteTextString("attStmt"); att.WriteStartMap(0); att.WriteEndMap();
        att.WriteTextString("authData"); att.WriteByteString(authData.ToArray());
        att.WriteEndMap();

        return new JsonObject
        {
            ["id"] = B64Url(_credentialId), ["rawId"] = B64Url(_credentialId), ["type"] = "public-key",
            ["response"] = new JsonObject
            {
                ["clientDataJSON"] = B64Url(clientData), ["attestationObject"] = B64Url(att.Encode()), ["transports"] = new JsonArray("internal"),
            },
            ["clientExtensionResults"] = new JsonObject(),
        }.ToJsonString();
    }

    /// <summary>navigator.credentials.get(): the assertion JSON the app sends to the server.</summary>
    public string Get(JsonElement options)
    {
        var rpId = options.TryGetProperty("rpId", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()! : Host;
        CheckRpId(rpId);
        if (rpId != _rpId) throw new InvalidOperationException("NotAllowedError: this passkey belongs to another site");
        var clientData = ClientData("webauthn.get", options.GetProperty("challenge").GetString()!);
        _counter++;
        var authData = SHA256.HashData(Encoding.UTF8.GetBytes(rpId)).Concat(new byte[] { 0x01 | 0x04 }).Concat(BigEndian(_counter)).ToArray();
        var signature = _key.SignData(authData.Concat(SHA256.HashData(clientData)).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new JsonObject
        {
            ["id"] = B64Url(_credentialId), ["rawId"] = B64Url(_credentialId), ["type"] = "public-key",
            ["response"] = new JsonObject
            {
                ["clientDataJSON"] = B64Url(clientData), ["authenticatorData"] = B64Url(authData),
                ["signature"] = B64Url(signature), ["userHandle"] = B64Url(_userHandle),
            },
            ["clientExtensionResults"] = new JsonObject(),
        }.ToJsonString();
    }

    private static byte[] BigEndian(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
}
