using CommunityToolkit.Mvvm.ComponentModel;
using FiscApp.Services.Interfaces;

namespace FiscApp.ViewModels;

/// <summary>
/// Backs ReceiptPage: shows one receipt full size. Opened with "Receipt?id=5" (download from
/// the API) or "Receipt?path=..." (a photo on the phone that hasn't been uploaded yet).
/// </summary>
public partial class ReceiptViewModel : BaseViewModel, IQueryAttributable
{
    private readonly ITransactionApiClient api;

    [ObservableProperty]
    private ImageSource? image;

    [ObservableProperty]
    private bool isLoading;

    // Shown instead of the image when it can't be loaded. Empty = hidden.
    [ObservableProperty]
    private string errorMessage = string.Empty;

    public ReceiptViewModel(ITransactionApiClient api)
    {
        this.api = api;
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // async void is acceptable here: Shell calls this method and can't await it, and every
        // failure is caught below and shown on the page.
        if (query.TryGetValue("path", out var pathValue) && pathValue?.ToString() is { Length: > 0 } path)
        {
            ShowLocalFile(path);
        }
        else if (query.TryGetValue("id", out var idValue) && int.TryParse(idValue?.ToString(), out var id))
        {
            await DownloadAsync(id);
        }
        else
        {
            ErrorMessage = "No receipt to show.";
        }
    }

    private void ShowLocalFile(string path)
    {
        if (File.Exists(path))
        {
            Image = ImageSource.FromFile(path);
        }
        else
        {
            ErrorMessage = "This photo is no longer on the phone.";
        }
    }

    private async Task DownloadAsync(int id)
    {
        IsLoading = true;
        ErrorMessage = string.Empty;
        try
        {
            var result = await api.GetReceiptAsync(id);
            if (result.IsSuccess && result.Value is { Length: > 0 } bytes)
            {
                // A new MemoryStream each time the image asks, as ImageSource.FromStream expects.
                Image = ImageSource.FromStream(() => new MemoryStream(bytes));
            }
            else
            {
                ErrorMessage = result.IsNotFound
                    ? "This transaction has no receipt any more."
                    : result.ErrorMessage;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ErrorMessage = "You're offline. Receipts that are already uploaded can be viewed once you're back online.";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
