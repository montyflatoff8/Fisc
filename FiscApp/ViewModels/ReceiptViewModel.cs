using CommunityToolkit.Mvvm.ComponentModel;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace FiscApp.ViewModels;

/// <summary>
/// Backs ReceiptPage: shows one receipt full size. Opened with "Receipt?id=5" (download from
/// the API) or "Receipt?path=..." (a photo on the phone that hasn't been uploaded yet).
/// </summary>
public partial class ReceiptViewModel : BaseViewModel, IQueryAttributable
{
    private readonly ITransactionApiClient api;
    private readonly ILogger<ReceiptViewModel> logger;

    [ObservableProperty]
    private ImageSource? image;

    [ObservableProperty]
    private bool isLoading;

    // Shown instead of the image when it can't be loaded. Empty = hidden.
    [ObservableProperty]
    private string errorMessage = string.Empty;

    public ReceiptViewModel(ITransactionApiClient api, ILogger<ReceiptViewModel> logger)
    {
        this.api = api;
        this.logger = logger;
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // async void is acceptable here: Shell calls this method and can't await it.
        // Entry guard for the receipt viewer: nothing may escape an async void and crash the app.
        try
        {
            if (query.TryGetValue("path", out object? pathValue) && pathValue?.ToString() is { Length: > 0 } path)
            {
                ShowLocalFile(path);
            }
            else if (query.TryGetValue("id", out object? idValue) && int.TryParse(idValue?.ToString(), out int id))
            {
                await DownloadAsync(id);
            }
            else
            {
                logger.LogWarning("Receipt page opened without a receipt to show");
                ErrorMessage = "No receipt to show.";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Receipt page failed to load");
            IsLoading = false;
            ErrorMessage = "The receipt couldn't be shown. Please try again.";
        }
    }

    private void ShowLocalFile(string path)
    {
        if (File.Exists(path))
        {
            logger.LogDebug("Showing a receipt photo stored on the phone");
            Image = ImageSource.FromFile(path);
        }
        else
        {
            logger.LogWarning("Receipt photo is no longer on the phone");
            ErrorMessage = "This photo is no longer on the phone.";
        }
    }

    private async Task DownloadAsync(int id)
    {
        IsLoading = true;
        ErrorMessage = string.Empty;
        try
        {
            ApiResult<byte[]> result = await api.GetReceiptAsync(id);
            if (result.IsSuccess && result.Value is { Length: > 0 } bytes)
            {
                logger.LogDebug("Downloaded receipt for transaction {TransactionId}", id);

                // A new MemoryStream each time the image asks, as ImageSource.FromStream expects.
                Image = ImageSource.FromStream(() =>
                {
                    MemoryStream stream = new MemoryStream(bytes);

                    return stream;
                });
            }
            else
            {
                logger.LogWarning("Receipt download for transaction {TransactionId} failed with status {StatusCode}",
                    id, result.StatusCode);
                ErrorMessage = result.IsNotFound
                    ? "This transaction has no receipt any more."
                    : result.ErrorMessage;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Receipt download for transaction {TransactionId}: API unreachable", id);
            ErrorMessage = "You're offline. Receipts that are already uploaded can be viewed once you're back online.";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
