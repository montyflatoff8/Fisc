using System.Text;
using FiscApp.Services.Auth;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiscApp.Tests;

/// <summary>
/// Reading the signed-in username out of the login token, for the "Signed in as ..." label.
/// </summary>
public class JwtClaimsTests
{
    private static string Token(string payloadJson)
    {
        string header = Base64Url("""{"alg":"HS256","typ":"JWT"}""");
        string payload = Base64Url(payloadJson);
        string token = $"{header}.{payload}.signature";

        return token;
    }

    private static string Base64Url(string json)
    {
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return encoded;
    }

    [Fact]
    public void ReadName_ReturnsTheNameClaim()
    {
        string token = Token("""{"sub":"demo","name":"demo","jti":"abc"}""");

        string? name = JwtClaims.ReadName(token, NullLogger.Instance);

        Assert.Equal("demo", name);
    }

    [Fact]
    public void ReadName_DecodesUnpaddedBase64UrlPayloads()
    {
        // Lengths that need 1 and 2 '=' of padding, plus characters that encode to '-' and '_'.
        string first = Token("""{"name":"a?b>c"}""");
        string second = Token("""{"name":"ab?>"}""");

        Assert.Equal("a?b>c", JwtClaims.ReadName(first, NullLogger.Instance));
        Assert.Equal("ab?>", JwtClaims.ReadName(second, NullLogger.Instance));
    }

    [Fact]
    public void ReadName_NoNameClaim_ReturnsNull()
    {
        string token = Token("""{"sub":"demo"}""");

        Assert.Null(JwtClaims.ReadName(token, NullLogger.Instance));
    }

    [Theory]
    [InlineData("not-a-jwt")]
    [InlineData("a.%%%.c")]
    [InlineData("a.bm90IGpzb24.c")]
    public void ReadName_MalformedToken_ReturnsNull(string token)
    {
        Assert.Null(JwtClaims.ReadName(token, NullLogger.Instance));
    }
}
