using FiscApi.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace FiscApi.Authentication;

public class DemoUser
{
    public required string Username { get; init; }
    public required string PasswordHash { get; init; }
}

/// <summary>
/// Holds the demo account. The plain password comes from User Secrets and is hashed once at
/// startup; after that only the hash is kept in memory, and logins are checked against it
/// with PasswordHasher (the same check the class Horse API uses).
/// Never logs the username, the password or the hash.
/// </summary>
public class DemoUserStore
{
    private readonly PasswordHasher<DemoUser> _passwordHasher = new PasswordHasher<DemoUser>();
    private readonly DemoUser? _user;

    public DemoUserStore(IOptions<AuthenticationOptions> options, ILogger<DemoUserStore> logger)
    {
        DemoUserOptions demo = options.Value.DemoUser;

        if (string.IsNullOrWhiteSpace(demo.Password))
        {
            // No password configured = nobody can log in.
            logger.LogWarning("No demo user password is configured; every login will be refused");
        }
        else
        {
            DemoUser placeholder = new DemoUser { Username = demo.Username, PasswordHash = string.Empty };
            _user = new DemoUser
            {
                Username = demo.Username,
                PasswordHash = _passwordHasher.HashPassword(placeholder, demo.Password)
            };
            logger.LogInformation("Demo user is ready");
        }
    }

    // Usernames are case-insensitive; passwords are not.
    public bool TryGetUser(string username, out DemoUser user)
    {
        user = _user!;
        bool found = _user is not null && string.Equals(_user.Username, username, StringComparison.OrdinalIgnoreCase);

        return found;
    }

    public bool VerifyPassword(DemoUser user, string password)
    {
        PasswordVerificationResult result = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        bool verified = result != PasswordVerificationResult.Failed;

        return verified;
    }
}
