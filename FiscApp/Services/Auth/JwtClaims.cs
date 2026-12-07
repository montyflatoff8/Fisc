using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FiscApp.Services.Auth;

/// <summary>
/// Reads claims out of the JWT the API gave us, so the app can show who is signed in.
/// The API puts the username in the standard "name" claim (see FiscApi JwtTokenService).
/// This only DECODES the token - it doesn't verify the signature. That's fine for display:
/// the API still checks the signature on every request. Never logs the token or the name.
/// </summary>
public static class JwtClaims
{
    private const string NameClaim = "name";

    // Null when the token isn't a JWT, its payload can't be decoded, or it has no name claim.
    public static string? ReadName(string token, ILogger logger)
    {
        string? name = null;
        string[] parts = token.Split('.');

        // A JWT is header.payload.signature - the claims are in the middle part.
        if (parts.Length == 3)
        {
            try
            {
                byte[] payloadBytes = DecodeBase64Url(parts[1]);
                using JsonDocument payload = JsonDocument.Parse(payloadBytes);

                if (payload.RootElement.ValueKind == JsonValueKind.Object
                    && payload.RootElement.TryGetProperty(NameClaim, out JsonElement nameElement)
                    && nameElement.ValueKind == JsonValueKind.String)
                {
                    name = nameElement.GetString();
                }
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                logger.LogWarning(ex, "Couldn't read the signed-in name from the login token");
                name = null;
            }
        }
        else
        {
            logger.LogWarning("Login token isn't in JWT format; signed-in name unavailable");
        }

        return name;
    }

    // JWTs use base64url: '-' and '_' instead of '+' and '/', and no '=' padding.
    private static byte[] DecodeBase64Url(string value)
    {
        StringBuilder base64 = new StringBuilder(value.Replace('-', '+').Replace('_', '/'));
        while (base64.Length % 4 != 0)
        {
            base64.Append('=');
        }

        byte[] bytes = Convert.FromBase64String(base64.ToString());

        return bytes;
    }
}
