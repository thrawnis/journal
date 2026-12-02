using Journal.Data;
using Journal.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace Journal.Auth;

/// <summary>
/// ASP.NET Identity keeps the authenticator (TOTP) secret and the recovery
/// codes in AspNetUserTokens as plain text. This store encrypts them with the
/// server master key, so a database copy can't be used to generate codes.
/// </summary>
public class ProtectedUserStore(AppDbContext context, EncryptionService encryption, IdentityErrorDescriber? describer = null)
    : UserStore<ApplicationUser, IdentityRole, AppDbContext>(context, describer)
{
    public override Task SetTokenAsync(ApplicationUser user, string loginProvider, string name, string? value, CancellationToken cancellationToken)
    {
        var stored = value is null ? null : encryption.ProtectServerSecret(value, $"{loginProvider}:{name}:{user.Id}");
        return base.SetTokenAsync(user, loginProvider, name, stored, cancellationToken);
    }

    public override async Task<string?> GetTokenAsync(ApplicationUser user, string loginProvider, string name, CancellationToken cancellationToken)
    {
        var stored = await base.GetTokenAsync(user, loginProvider, name, cancellationToken);
        if (stored is null) return null;
        if (!EncryptionService.IsSealed(stored)) return stored;
        return encryption.UnprotectServerSecret(stored, $"{loginProvider}:{name}:{user.Id}");
    }
}
