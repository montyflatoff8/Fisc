using System.Globalization;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace FiscApp.Services.Auth;

/// <summary>
/// Stores the JWT in SecureStorage (Android Keystore / Windows DPAPI - encrypted by the OS),
/// never in Preferences or a plain file. Registered as a SINGLETON so the in-memory copy is shared.
/// Logs storage problems only - never the token or its expiry.
/// </summary>
public class SecureTokenStore : ITokenStore
{
    private const string TokenKey = "fiscapi_access_token";
    private const string ExpiryKey = "fiscapi_access_token_expires_utc";

    private readonly ILogger<SecureTokenStore> _logger;

    // Fallback: SecureStorage can throw (e.g. unpackaged Windows runs, a reset Android keystore).
    // Then the token lives only in memory - you stay logged in until the app closes.
    private string? _memoryToken;
    private DateTimeOffset? _memoryExpiry;

    public SecureTokenStore(ILogger<SecureTokenStore> logger)
    {
        _logger = logger;
    }

    public async Task SaveAsync(string token, DateTimeOffset expiresAtUtc)
    {
        _memoryToken = token;
        _memoryExpiry = expiresAtUtc;

        try
        {
            await SecureStorage.Default.SetAsync(TokenKey, token);
            // "O" = round-trip format, so it parses back to exactly the same instant.
            await SecureStorage.Default.SetAsync(ExpiryKey, expiresAtUtc.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            // Keep the in-memory copy; the app still works for this session.
            _logger.LogWarning(ex, "Secure storage unavailable; keeping the login for this session only");
        }
    }

    public async Task<string?> GetTokenAsync()
    {
        string? token = _memoryToken;
        DateTimeOffset? expiry = _memoryExpiry;

        if (token is null)
        {
            (token, expiry) = await ReadStoredTokenAsync();
        }

        // Missing, unreadable, or expired all mean the same thing: not logged in.
        if (string.IsNullOrEmpty(token) || expiry is null || expiry <= DateTimeOffset.UtcNow)
        {
            if (token is not null)
            {
                _logger.LogInformation("Stored login has expired");
            }

            await ClearAsync();
            token = null;
        }
        else
        {
            _memoryToken = token;
            _memoryExpiry = expiry;
        }

        return token;
    }

    public Task ClearAsync()
    {
        _memoryToken = null;
        _memoryExpiry = null;

        try
        {
            SecureStorage.Default.Remove(TokenKey);
            SecureStorage.Default.Remove(ExpiryKey);
        }
        catch (Exception ex)
        {
            // Nothing stored, or storage unavailable - either way we're logged out.
            _logger.LogWarning(ex, "Couldn't clear the stored login");
        }

        return Task.CompletedTask;
    }

    // Reads the token and its expiry from SecureStorage. Unreadable storage = no token.
    private async Task<(string? Token, DateTimeOffset? Expiry)> ReadStoredTokenAsync()
    {
        string? token = null;
        DateTimeOffset? expiry = null;

        try
        {
            token = await SecureStorage.Default.GetAsync(TokenKey);
            string? expiryText = await SecureStorage.Default.GetAsync(ExpiryKey);
            if (DateTimeOffset.TryParse(expiryText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed))
            {
                expiry = parsed;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Secure storage unreadable; treating the user as logged out");
            token = null;
        }

        return (token, expiry);
    }
}
