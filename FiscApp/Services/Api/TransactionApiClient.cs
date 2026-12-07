using System.Net.Http.Headers;
using System.Net.Http.Json;
using FiscApp.Models.Api;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace FiscApp.Services.Api;

/// <summary>
/// Typed HttpClient for api/transactions. Its HttpClient pipeline includes AuthTokenHandler
/// (see MauiProgram), so no method here ever touches the token - the handler adds it.
/// This class only knows URLs, JSON, and status codes; what to DO with a 401 or 409 is the
/// ViewModel's decision. Network failures (HttpRequestException, timeouts) are left to the
/// callers, which catch and log them where they decide what happens next.
/// </summary>
public class TransactionApiClient : ITransactionApiClient
{
    private const string Route = "api/transactions";   // relative: joined onto ApiSettings.BaseAddress

    private readonly HttpClient _http;
    private readonly ILogger<TransactionApiClient> _logger;

    public TransactionApiClient(HttpClient http, ILogger<TransactionApiClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<ApiResult<IReadOnlyList<TransactionDto>>> GetAllAsync(
        string? type = null, string? category = null, CancellationToken cancellationToken = default)
    {
        // Only add filters that have a value, and URL-encode them ("Eating Out" -> "Eating%20Out").
        List<string> query = new List<string>();
        if (!string.IsNullOrWhiteSpace(type))
        {
            query.Add($"type={Uri.EscapeDataString(type.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            query.Add($"category={Uri.EscapeDataString(category.Trim())}");
        }

        string url = query.Count == 0
            ? Route
            : $"{Route}?{string.Join("&", query)}";

        using HttpResponseMessage response = await _http.GetAsync(url, cancellationToken);
        ApiResult<IReadOnlyList<TransactionDto>> result = await ReadAsync<IReadOnlyList<TransactionDto>>(response, "GET transactions", cancellationToken);

        return result;
    }

    public async Task<ApiResult<TransactionDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.GetAsync($"{Route}/{id}", cancellationToken);
        ApiResult<TransactionDto> result = await ReadAsync<TransactionDto>(response, "GET transaction", cancellationToken);

        return result;
    }

    public async Task<ApiResult<TransactionDto>> CreateAsync(TransactionWriteDto transaction, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.PostAsJsonAsync(Route, transaction, ApiJson.Options, cancellationToken);
        ApiResult<TransactionDto> result = await ReadAsync<TransactionDto>(response, "POST transaction", cancellationToken);

        return result;
    }

    public async Task<ApiResult> UpdateAsync(int id, TransactionWriteDto transaction, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.PutAsJsonAsync($"{Route}/{id}", transaction, ApiJson.Options, cancellationToken);
        ApiResult result = await ReadNoContentAsync(response, "PUT transaction", cancellationToken);

        return result;
    }

    public async Task<ApiResult> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.DeleteAsync($"{Route}/{id}", cancellationToken);
        ApiResult result = await ReadNoContentAsync(response, "DELETE transaction", cancellationToken);

        return result;
    }

    public async Task<ApiResult> UploadReceiptAsync(int id, Stream image, string contentType, CancellationToken cancellationToken = default)
    {
        // multipart/form-data with one part named "file" (matches IFormFile file in ReceiptsController).
        using MultipartFormDataContent form = new MultipartFormDataContent();
        StreamContent file = new StreamContent(image);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        string fileName = contentType == "image/png"
            ? "receipt.png"
            : "receipt.jpg";
        form.Add(file, "file", fileName);

        using HttpResponseMessage response = await _http.PostAsync($"{Route}/{id}/receipt", form, cancellationToken);
        ApiResult result = await ReadNoContentAsync(response, "POST receipt", cancellationToken);

        return result;
    }

    public async Task<ApiResult<byte[]>> GetReceiptAsync(int id, CancellationToken cancellationToken = default)
    {
        ApiResult<byte[]> result;
        using HttpResponseMessage response = await _http.GetAsync($"{Route}/{id}/receipt", cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            result = ApiResult<byte[]>.Success((int)response.StatusCode, bytes);
        }
        else
        {
            ApiProblem? problem = await ReadFailureAsync(response, "GET receipt", cancellationToken);
            result = ApiResult<byte[]>.Failure((int)response.StatusCode, problem);
        }

        return result;
    }

    public async Task<ApiResult> DeleteReceiptAsync(int id, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.DeleteAsync($"{Route}/{id}/receipt", cancellationToken);
        ApiResult result = await ReadNoContentAsync(response, "DELETE receipt", cancellationToken);

        return result;
    }

    // ---- Turning an HTTP response into an ApiResult (one place, so every call behaves the same) ----

    // Success with a body (200/201): deserialize it. Failure: read the problem details, if any.
    private async Task<ApiResult<T>> ReadAsync<T>(HttpResponseMessage response, string call, CancellationToken cancellationToken)
    {
        ApiResult<T> result;

        if (response.IsSuccessStatusCode)
        {
            T? value = await response.Content.ReadFromJsonAsync<T>(ApiJson.Options, cancellationToken);
            result = ApiResult<T>.Success((int)response.StatusCode, value!);
        }
        else
        {
            ApiProblem? problem = await ReadFailureAsync(response, call, cancellationToken);
            result = ApiResult<T>.Failure((int)response.StatusCode, problem);
        }

        return result;
    }

    // Success with no body (204 from PUT/DELETE).
    private async Task<ApiResult> ReadNoContentAsync(HttpResponseMessage response, string call, CancellationToken cancellationToken)
    {
        ApiResult result;

        if (response.IsSuccessStatusCode)
        {
            result = ApiResult.Success((int)response.StatusCode);
        }
        else
        {
            ApiProblem? problem = await ReadFailureAsync(response, call, cancellationToken);
            result = ApiResult.Failure((int)response.StatusCode, problem);
        }

        return result;
    }

    private async Task<ApiProblem?> ReadFailureAsync(HttpResponseMessage response, string call, CancellationToken cancellationToken)
    {
        _logger.LogDebug("{Call} returned status {StatusCode}", call, (int)response.StatusCode);
        ApiProblem? problem = await ApiJson.ReadProblemAsync(response, _logger, cancellationToken);

        return problem;
    }
}
