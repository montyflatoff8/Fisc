using System.Net.Http.Json;
using FiscApp.Models.Api;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace FiscApp.Services.Auth;

/// <summary>
/// Calls POST api/auth/login and saves the token. Gets its OWN HttpClient (see MauiProgram)
/// WITHOUT AuthTokenHandler, so an old/expired token is never sent along with a login.
/// Logs outcomes only: never the username, password or token.
/// </summary>
public class AuthService : IAuthService
{
    // Treat the token as expired 30s early, so it can't run out halfway through a request.
    private static readonly TimeSpan ExpirySafetyMargin = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly ITokenStore _tokenStore;
    private readonly ILogger<AuthService> _logger;

    public AuthService(HttpClient http, ITokenStore tokenStore, ILogger<AuthService> logger)
    {
        _http = http;
        _tokenStore = tokenStore;
        _logger = logger;
    }

    public async Task<ApiResult> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        ApiResult result;
        LoginRequestDto request = new LoginRequestDto(username.Trim(), password);
        using HttpResponseMessage response = await _http.PostAsJsonAsync("api/auth/login", request, ApiJson.Options, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            // For login, 401 means "wrong username or password" - NOT "your session expired".
            _logger.LogWarning("Login refused with status {StatusCode}", (int)response.StatusCode);
            ApiProblem? problem = await ApiJson.ReadProblemAsync(response, _logger, cancellationToken);
            result = ApiResult.Failure((int)response.StatusCode, problem);
        }
        else
        {
            LoginResponseDto login = await response.Content.ReadFromJsonAsync<LoginResponseDto>(ApiJson.Options, cancellationToken)
                ?? throw new InvalidOperationException("Login succeeded but the response body was empty.");

            DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddSeconds(login.ExpiresIn) - ExpirySafetyMargin;
            await _tokenStore.SaveAsync(login.AccessToken, expiresAt);
            _logger.LogInformation("Logged in; token valid for {Seconds} seconds", login.ExpiresIn);
            result = ApiResult.Success((int)response.StatusCode);
        }

        return result;
    }

    // There's no logout endpoint: JWTs aren't stored on the server, so "logging out" just means
    // the app forgets its token. (The token itself stays valid until it expires.)
    public Task LogoutAsync()
    {
        _logger.LogInformation("Logging out");
        Task cleared = _tokenStore.ClearAsync();

        return cleared;
    }

    public async Task<bool> IsLoggedInAsync()
    {
        string? token = await _tokenStore.GetTokenAsync();
        bool loggedIn = token is not null;

        return loggedIn;
    }

    // Read from the token itself, so it's the name the API signed in - not whatever was typed.
    public async Task<string?> GetSignedInUsernameAsync()
    {
        string? username = null;
        string? token = await _tokenStore.GetTokenAsync();

        if (token is not null)
        {
            username = JwtClaims.ReadName(token, _logger);
        }

        return username;
    }
}
