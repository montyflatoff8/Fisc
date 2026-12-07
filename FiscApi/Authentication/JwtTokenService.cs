using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using FiscApi.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FiscApi.Authentication;

/// <summary>
/// Builds and signs a JWT for a user who just logged in. The API never stores tokens: it
/// trusts any token whose signature, issuer, audience and expiry check out (see Program.cs).
/// Logs that a token was issued and its lifetime - never the token or who it's for.
/// </summary>
public class JwtTokenService
{
    private readonly AuthenticationOptions _options;
    private readonly ILogger<JwtTokenService> _logger;

    public JwtTokenService(IOptions<AuthenticationOptions> options, ILogger<JwtTokenService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public (string Token, int ExpiresInSeconds) GenerateToken(DemoUser user)
    {
        SymmetricSecurityKey key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
        SigningCredentials credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        DateTime issuedAt = DateTime.UtcNow;

        // Claims = facts about the user carried inside the token. Never put secrets here:
        // a JWT is signed, not encrypted, so anyone can read it (try jwt.io).
        Claim[] claims =
        [
            new Claim(JwtRegisteredClaimNames.Sub, user.Username),
            new Claim(JwtRegisteredClaimNames.Name, user.Username),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        ];

        JwtSecurityToken token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: issuedAt,
            expires: issuedAt.AddMinutes(_options.AccessTokenMinutes),
            signingCredentials: credentials);

        string encoded = new JwtSecurityTokenHandler().WriteToken(token);
        int expiresInSeconds = _options.AccessTokenMinutes * 60;
        _logger.LogDebug("Issued an access token valid for {Minutes} minutes", _options.AccessTokenMinutes);

        return (encoded, expiresInSeconds);
    }
}
