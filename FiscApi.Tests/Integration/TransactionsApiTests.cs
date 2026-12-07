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

    // An anonymous object shaped like the API's JSON request body.
    private static object NewTransaction(string description = "Coffee", decimal amount = 4.50m)
    {
        object transaction = new
        {
            date = new DateTime(2026, 11, 2),
            amount,
            type = "Expense",
            category = "Eating Out",
            description,
            notes = (string?)null
        };

        return transaction;
    }

    [Fact]
    public async Task GetAll_WithoutToken_Returns200()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("api/transactions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutToken_Returns401()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync("api/transactions", NewTransaction("No token"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync("api/auth/login", new { username = "demo", password = "wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithToken_Returns201WithIdAndNoReceipt()
    {
        HttpClient client = await _factory.CreateLoggedInClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync("api/transactions", NewTransaction("Lunch", 12.25m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        TransactionResponse? created = await response.Content.ReadFromJsonAsync<TransactionResponse>();
        Assert.True(created!.Id > 0);
        Assert.Equal("Lunch", created.Description);
        Assert.False(created.HasReceipt);
    }

    [Fact]
    public async Task Create_SameTransactionTwice_Returns409()
    {
        HttpClient client = await _factory.CreateLoggedInClientAsync();
        object transaction = NewTransaction("Duplicate check", 9.99m);

        await client.PostAsJsonAsync("api/transactions", transaction);
        HttpResponseMessage second = await client.PostAsJsonAsync("api/transactions", transaction);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Create_WithInvalidAmount_Returns400WithFieldError()
    {
        HttpClient client = await _factory.CreateLoggedInClientAsync();

        HttpResponseMessage response = await client.PostAsJsonAsync("api/transactions", NewTransaction("Bad amount", 0m));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"amount\"", body);
    }

    [Fact]
    public async Task Delete_MissingTransaction_Returns404()
    {
        HttpClient client = await _factory.CreateLoggedInClientAsync();

        HttpResponseMessage response = await client.DeleteAsync("api/transactions/99999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
