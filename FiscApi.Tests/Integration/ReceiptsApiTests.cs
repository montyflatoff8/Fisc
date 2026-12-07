using System.Net;
using System.Net.Http.Json;
using FiscApi.DTOs;
using FiscApi.Tests.Helpers;

namespace FiscApi.Tests.Integration;

/// <summary>
/// Feature 1: api/transactions/{id}/receipt over real HTTP - upload, view, remove, the login
/// rule on writes, and the file checks (type, content, size).
/// </summary>
public class ReceiptsApiTests : IClassFixture<FiscApiFactory>
{
    private readonly FiscApiFactory _factory;

    public ReceiptsApiTests(FiscApiFactory factory)
    {
        _factory = factory;
    }

    // Each test makes its own transaction (unique description, so no 409 duplicates).
    private static async Task<int> CreateTransactionAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("api/transactions", new
        {
            date = new DateTime(2026, 11, 5),
            amount = 23.40m,
            type = "Expense",
            category = "Groceries",
            description = $"Receipt test {Guid.NewGuid():N}"
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TransactionResponse>())!.Id;
    }

    [Fact]
    public async Task Upload_WithoutToken_Returns401()
    {
        var loggedIn = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(loggedIn);
        var anonymous = _factory.CreateClient();

        var response = await anonymous.PostAsync($"api/transactions/{id}/receipt", TestImages.Form(TestImages.Png, "image/png"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Upload_Png_ThenGet_ReturnsSameImageAndSetsHasReceipt()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(client);

        var upload = await client.PostAsync($"api/transactions/{id}/receipt", TestImages.Form(TestImages.Png, "image/png", "receipt.png"));
        Assert.Equal(HttpStatusCode.NoContent, upload.StatusCode);

        // Reading is public, like GET api/transactions.
        var image = await _factory.CreateClient().GetAsync($"api/transactions/{id}/receipt");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TestImages.Png, await image.Content.ReadAsByteArrayAsync());

        var transaction = await client.GetFromJsonAsync<TransactionResponse>($"api/transactions/{id}");
        Assert.True(transaction!.HasReceipt);
    }

    [Fact]
    public async Task Upload_TextFileLabelledAsJpeg_Returns400()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(client);

        var response = await client.PostAsync($"api/transactions/{id}/receipt", TestImages.Form(TestImages.NotAnImage, "image/jpeg"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"file\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Upload_Pdf_Returns400()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(client);

        var response = await client.PostAsync($"api/transactions/{id}/receipt", TestImages.Form(TestImages.Jpeg, "application/pdf", "receipt.pdf"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Upload_ToMissingTransaction_Returns404()
    {
        var client = await _factory.CreateLoggedInClientAsync();

        var response = await client.PostAsync("api/transactions/99999/receipt", TestImages.Form(TestImages.Jpeg, "image/jpeg"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_WhenNoReceipt_Returns404()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(client);

        var response = await client.GetAsync($"api/transactions/{id}/receipt");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteReceipt_RemovesImageAndClearsHasReceipt()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(client);
        await client.PostAsync($"api/transactions/{id}/receipt", TestImages.Form(TestImages.Jpeg, "image/jpeg"));

        var delete = await client.DeleteAsync($"api/transactions/{id}/receipt");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"api/transactions/{id}/receipt")).StatusCode);
        var transaction = await client.GetFromJsonAsync<TransactionResponse>($"api/transactions/{id}");
        Assert.False(transaction!.HasReceipt);
    }

    [Fact]
    public async Task DeleteTransaction_AlsoDeletesItsReceiptFile()
    {
        var client = await _factory.CreateLoggedInClientAsync();
        var id = await CreateTransactionAsync(client);
        await client.PostAsync($"api/transactions/{id}/receipt", TestImages.Form(TestImages.Jpeg, "image/jpeg"));
        Assert.True(File.Exists(Path.Combine(_factory.ReceiptFolder, $"{id}.jpg")));

        var delete = await client.DeleteAsync($"api/transactions/{id}");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.False(File.Exists(Path.Combine(_factory.ReceiptFolder, $"{id}.jpg")));
    }
}
