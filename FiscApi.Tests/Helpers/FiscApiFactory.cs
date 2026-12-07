using System.Net.Http.Headers;
using System.Net.Http.Json;
using FiscApi.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FiscApi.Tests.Helpers;

/// <summary>
/// Starts the real FiscApi in memory for integration tests. Same Program.cs, controllers,
/// services and JWT checks as normal; only these differ:
///   - transactions live in an InMemoryTransactionRepository (not the JSON file or SQL Server),
///   - receipt images go to a temporary folder that's deleted afterwards,
///   - the signing key and demo password are test values (the real ones are in User Secrets).
/// </summary>
public class FiscApiFactory : WebApplicationFactory<Program>
{
    public const string Username = "demo";
    public const string Password = "test-password-123";

    public InMemoryTransactionRepository Repository { get; } = new InMemoryTransactionRepository();

    public string ReceiptFolder { get; } =
        Path.Combine(Path.GetTempPath(), "FiscApi.Tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Not "Development": no Docker start-up, no migrations, no User Secrets.
        builder.UseEnvironment("Testing");

        builder.UseSetting("DataSource:Provider", "Json");
        builder.UseSetting("Authentication:Enabled", "true");
        builder.UseSetting("Authentication:SigningKey", "test-only-signing-key-that-is-long-enough-for-hmac-sha256");
        builder.UseSetting("Authentication:DemoUser:Username", Username);
        builder.UseSetting("Authentication:DemoUser:Password", Password);
        builder.UseSetting("Receipts:Folder", ReceiptFolder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITransactionRepository>();
            services.AddSingleton<ITransactionRepository>(Repository);
        });
    }

    /// <summary>An HttpClient already logged in as the demo user.</summary>
    public async Task<HttpClient> CreateLoggedInClientAsync()
    {
        HttpClient client = CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("api/auth/login", new { username = Username, password = Password });
        response.EnsureSuccessStatusCode();

        LoginBody? login = await response.Content.ReadFromJsonAsync<LoginBody>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);

        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(ReceiptFolder))
        {
            Directory.Delete(ReceiptFolder, recursive: true);
        }
    }

    private record LoginBody(string AccessToken);
}
