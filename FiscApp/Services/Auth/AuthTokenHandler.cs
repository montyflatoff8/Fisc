using System.Net.Http.Headers;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace FiscApp.Services.Auth;

/// <summary>
/// Sits in the HttpClient pipeline of the transactions API client and adds
/// "Authorization: Bearer &lt;token&gt;" to every outgoing request when we have a token.
/// Same idea as setting Bearer auth once on the whole Postman collection: no API method
/// has to remember to attach the token itself. Never logs the token.
/// </summary>
public class AuthTokenHandler : DelegatingHandler
{
    private readonly ITokenStore _tokenStore;
    private readonly ILogger<AuthTokenHandler> _logger;

    public AuthTokenHandler(ITokenStore tokenStore, ILogger<AuthTokenHandler> logger)
    {
        _tokenStore = tokenStore;
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // No token (logged out or expired) = send without the header. GETs still work;
        // writes come back 401 and the app sends the user to the login page.
        string? token = await _tokenStore.GetTokenAsync();
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else
        {
            _logger.LogDebug("Sending {Method} without a token (logged out)", request.Method);
        }

        // Pass the request on to the next handler (eventually the network).
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);

        return response;
    }
}
