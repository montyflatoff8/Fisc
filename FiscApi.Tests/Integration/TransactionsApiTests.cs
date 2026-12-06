using System.Net;
using System.Net.Http.Json;
using FiscApi.DTOs;
using FiscApi.Tests.Helpers;

namespace FiscApi.Tests.Integration;

/// <summary>
/// The transactions endpoints over real HTTP, including the JWT login rules:
/// reads are public, writes need a token.
/// </summary>
public class TransactionsApiTests : IClassFixture<FiscApiFactory>
{
    private readonly FiscApiFactory _factory;

    public TransactionsApiTests(FiscApiFactory factory)
    {
        _factory = factory;
    }

    private static object NewTransaction(string description = "Coffee", decimal amount = 4.50m) => new
    {
        date = new DateTime(2026, 11, 2),
        amount,
        type = "Expense",
        category = "Eating Out",
        description,
        notes = (string?)null
    };

    [Fact]
    public async Task GetAll_WithoutToken_Returns200()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("api/transactions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutToken_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("api/transactions", NewTransaction("No token"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("api/auth/login", new { username = "demo", password = "wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithToken_Returns201WithIdAndNoReceipt()
    {
        var client = await _factory.CreateLoggedInClientAsync();

        var response = await client.PostAsJsonAsync("api/transactions", NewTransaction("Lunch", 12.25m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<TransactionResponse>();
        Assert.True(created!.Id > 0);
        Assert.Equal("Lunch", created.Description);
        Assert.False(created.HasReceipt);
    }

    [Fact]
    public async Task Create_SameTransactionTwice_Returns409()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var transaction = NewTransaction("Duplicate check", 9.99m);

        await client.PostAsJsonAsync("api/transactions", transaction);
        var second = await client.PostAsJsonAsync("api/transactions", transaction);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Create_WithInvalidAmount_Returns400WithFieldError()
    {
        var client = await _factory.CreateLoggedInClientAsync();

        var response = await client.PostAsJsonAsync("api/transactions", NewTransaction("Bad amount", 0m));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"amount\"", body);
    }

    [Fact]
    public async Task Delete_MissingTransaction_Returns404()
    {
        var client = await _factory.CreateLoggedInClientAsync();

        var response = await client.DeleteAsync("api/transactions/99999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
