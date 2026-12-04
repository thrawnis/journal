using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Auth;

/// <summary>
/// Passkeys (WebAuthn) via the Fido2 library: as the second factor after a
/// password, or on their own for passwordless sign-in. User verification (a
/// PIN, fingerprint or face) is always required, so a passkey alone is still
/// two factors: the device and what unlocks it.
/// </summary>
public class PasskeyService(PasskeyRelyingParty relyingParty, IHttpContextAccessor http, AppDbContext db)
{
    /// <summary>Checks passkeys for the address this request came from (see <see cref="PasskeyRelyingParty"/>).</summary>
    private IFido2 Fido2() => relyingParty.For(http.HttpContext?.Request ?? throw new InvalidOperationException("No request."));

    private static byte[] UserHandle(ApplicationUser user) => Encoding.UTF8.GetBytes(user.Id);

    public async Task<string> BeginRegistrationAsync(ApplicationUser user)
    {
        var existing = await db.PasskeyCredentials.Where(c => c.UserId == user.Id).Select(c => c.CredentialId).ToListAsync();
        var options = Fido2().RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = UserHandle(user), Name = user.UserName!, DisplayName = user.UserName! },
            ExcludeCredentials = existing.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(),
            AuthenticatorSelection = new AuthenticatorSelection
            {
                ResidentKey = ResidentKeyRequirement.Preferred,
                UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
        });
        return options.ToJson();
    }

    public async Task<UserPasskeyCredential> CompleteRegistrationAsync(ApplicationUser user, string attestationJson, string optionsJson, string? deviceName)
    {
        var response = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(attestationJson)
            ?? throw new InvalidOperationException("Invalid passkey response.");
        var options = CredentialCreateOptions.FromJson(optionsJson);
        if (!options.User.Id.AsSpan().SequenceEqual(UserHandle(user)))
            throw new InvalidOperationException("This passkey registration belongs to a different account.");

        var result = await Fido2().MakeNewCredentialAsync(new MakeNewCredentialParams
        {
            AttestationResponse = response,
            OriginalOptions = options,
            IsCredentialIdUniqueToUserCallback = async (args, ct) =>
                !await db.PasskeyCredentials.AnyAsync(c => c.CredentialId == args.CredentialId, ct),
        });

        var name = deviceName?.Trim();
        return new UserPasskeyCredential
        {
            UserId = user.Id,
            CredentialId = result.Id,
            PublicKey = result.PublicKey,
            SignCount = result.SignCount,
            DeviceName = string.IsNullOrEmpty(name) ? null : name[..Math.Min(name.Length, 100)],
        };
    }

    public async Task<string> BeginAuthenticationAsync(ApplicationUser user)
    {
        var mine = await db.PasskeyCredentials.Where(c => c.UserId == user.Id).Select(c => c.CredentialId).ToListAsync();
        return Fido2().GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = mine.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(),
            UserVerification = UserVerificationRequirement.Required,
        }).ToJson();
    }

    /// <summary>Verifies an assertion against one of this user's passkeys; returns it with its counter updated (not saved).</summary>
    public async Task<UserPasskeyCredential> CompleteAuthenticationAsync(ApplicationUser user, string assertionJson, string optionsJson)
    {
        var response = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(assertionJson)
            ?? throw new InvalidOperationException("Invalid passkey response.");
        var options = AssertionOptions.FromJson(optionsJson);
        var credential = await db.PasskeyCredentials.FirstOrDefaultAsync(c => c.UserId == user.Id && c.CredentialId == response.RawId)
            ?? throw new InvalidOperationException("That passkey isn't registered to this account.");

        var result = await Fido2().MakeAssertionAsync(new MakeAssertionParams
        {
            AssertionResponse = response,
            OriginalOptions = options,
            StoredPublicKey = credential.PublicKey,
            StoredSignatureCounter = credential.SignCount,
            IsUserHandleOwnerOfCredentialIdCallback = (args, _) =>
                Task.FromResult(args.UserHandle.AsSpan().SequenceEqual(UserHandle(user))),
        });
        credential.SignCount = result.SignCount;
        credential.LastUsedAt = DateTime.UtcNow;
        return credential;
    }

    /// <summary>Passwordless: no allow-list; the chosen passkey identifies the account.</summary>
    public string BeginPasswordlessAuthentication() =>
        Fido2().GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [],
            UserVerification = UserVerificationRequirement.Required,
        }).ToJson();

    public async Task<UserPasskeyCredential> CompletePasswordlessAuthenticationAsync(string assertionJson, string optionsJson)
    {
        var response = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(assertionJson)
            ?? throw new InvalidOperationException("Invalid passkey response.");
        var options = AssertionOptions.FromJson(optionsJson);
        var credential = await db.PasskeyCredentials.Include(c => c.User).FirstOrDefaultAsync(c => c.CredentialId == response.RawId)
            ?? throw new InvalidOperationException("That passkey isn't registered here.");

        var result = await Fido2().MakeAssertionAsync(new MakeAssertionParams
        {
            AssertionResponse = response,
            OriginalOptions = options,
            StoredPublicKey = credential.PublicKey,
            StoredSignatureCounter = credential.SignCount,
            IsUserHandleOwnerOfCredentialIdCallback = (args, _) =>
                Task.FromResult(args.UserHandle is { Length: > 0 } && args.UserHandle.AsSpan().SequenceEqual(UserHandle(credential.User))),
        });
        if (response.Response.UserHandle is not { Length: > 0 })
            throw new InvalidOperationException("This passkey can't be used without a password.");
        credential.SignCount = result.SignCount;
        credential.LastUsedAt = DateTime.UtcNow;
        return credential;
    }
}
