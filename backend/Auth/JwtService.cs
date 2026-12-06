using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Journal.Models;
using Microsoft.IdentityModel.Tokens;

namespace Journal.Auth;

/// <summary>Short-lived (15 min) access tokens. Sessions continue through rotating refresh cookies.</summary>
public class JwtService(IConfiguration config)
{
    public const string Issuer = "Journal", Audience = "Journal";
    private readonly byte[] _key = Encoding.UTF8.GetBytes(config["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key not configured"));
    private readonly int _expiryMin = config.GetValue("Jwt:AccessTokenExpiryMinutes", 15);

    public const string FamilyClaim = "sfm";

    /// <param name="family">The sign-in (refresh-token family) the token belongs to: private journals are shown per sign-in.</param>
    public (string token, DateTime expiry) GenerateAccessToken(ApplicationUser user, string role, string family)
    {
        var expiry = DateTime.UtcNow.AddMinutes(_expiryMin);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(JwtRegisteredClaimNames.UniqueName, user.UserName!),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role),
            // Changes when the password or factors change: older tokens stop working (see Program.cs).
            new("sst", user.SecurityStamp ?? ""),
            new(FamilyClaim, family),
        };
        var creds = new SigningCredentials(new SymmetricSecurityKey(_key), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(Issuer, Audience, claims, expires: expiry, signingCredentials: creds);
        return (new JwtSecurityTokenHandler().WriteToken(token), expiry);
    }
}
