using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>
/// Server-owner tools, run on the server (needs shell access, so no web
/// attacker can use them):
///   docker compose exec api dotnet Journal.Api.dll users
///   docker compose exec api dotnet Journal.Api.dll reset-mfa &lt;username&gt;
///   docker compose exec api dotnet Journal.Api.dll reset-password &lt;username&gt;
///   docker compose exec api dotnet Journal.Api.dll unlock &lt;username&gt;
/// </summary>
public static class AdminCommands
{
    public static async Task<bool> TryRunAsync(IServiceProvider services, string[] args)
    {
        var cmd = args[0].ToLowerInvariant();
        if (cmd is not ("users" or "reset-mfa" or "reset-password" or "unlock" or "help")) return false;
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (cmd == "help")
        {
            Console.WriteLine("Commands: users | reset-mfa <username> | reset-password <username> | unlock <username>");
            return true;
        }
        if (cmd == "users")
        {
            foreach (var u in await db.Users.OrderBy(u => u.CreatedAt).ToListAsync())
                Console.WriteLine($"{u.UserName,-32} created {u.CreatedAt:yyyy-MM-dd}  2-step: {(u.MfaEnrolled ? "yes" : "no")}  entries: {await db.Entries.CountAsync(e => e.UserId == u.Id && e.ContentEncrypted != "")}");
            return true;
        }
        if (args.Length < 2) { Console.Error.WriteLine($"Usage: {cmd} <username>"); return true; }
        var user = await users.FindByNameAsync(args[1]);
        if (user is null) { Console.Error.WriteLine("No such user."); return true; }
        switch (cmd)
        {
            case "reset-mfa":
                await db.PasskeyCredentials.Where(c => c.UserId == user.Id).ExecuteDeleteAsync();
                await users.ResetAuthenticatorKeyAsync(user);
                await users.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes", null);
                user.MfaEnrolled = false; user.TotpEnrolled = false;
                await users.UpdateAsync(user);
                await users.UpdateSecurityStampAsync(user);
                Console.WriteLine($"Two-step sign-in removed for {user.UserName}. They'll set it up again at their next sign-in.");
                break;
            case "reset-password":
                var temp = Hashing.NewToken(12);
                var token = await users.GeneratePasswordResetTokenAsync(user);
                var r = await users.ResetPasswordAsync(user, token, temp);
                Console.WriteLine(r.Succeeded ? $"Temporary password for {user.UserName}: {temp}\nThey should change it in Settings → Security." : string.Join(" ", r.Errors.Select(e => e.Description)));
                break;
            case "unlock":
                await users.SetLockoutEndDateAsync(user, null);
                await users.ResetAccessFailedCountAsync(user);
                Console.WriteLine($"{user.UserName} unlocked.");
                break;
        }
        return true;
    }
}
