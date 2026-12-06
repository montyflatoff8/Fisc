using FiscApp.Services.Interfaces;

namespace FiscApp.Services.Receipts;

/// <summary>
/// MAUI implementation of IReceiptPhotoService: MediaPicker for the camera and gallery,
/// Permissions for the camera permission. Every photo is shrunk to at most 1600 px and
/// compressed to JPEG by MediaPicker itself (.NET 10), so uploads stay well under the
/// API's 5 MB limit, then copied into the app's own folder.
/// </summary>
public class ReceiptPhotoService : IReceiptPhotoService
{
    private const int MaxDimension = 1600;   // plenty to read a receipt
    private const int JpegQuality = 80;

    public bool IsCaptureSupported => MediaPicker.Default.IsCaptureSupported;

    public async Task<ReceiptPhotoResult> TakePhotoAsync()
    {
        if (!IsCaptureSupported)
        {
            return new ReceiptPhotoResult(ReceiptPhotoStatus.NotSupported);
        }

        // Ask the first time; if the user said no before, Android won't show the prompt again.
        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.Camera>();
        }

        if (status != PermissionStatus.Granted)
        {
            return new ReceiptPhotoResult(ReceiptPhotoStatus.PermissionDenied);
        }

        return await RunPickerAsync(() => MediaPicker.Default.CapturePhotoAsync(CreateOptions("Take a receipt photo")));
    }

    // The Android photo picker needs no storage permission, so there's nothing to ask for here.
    // PickPhotosAsync with SelectionLimit = 1 replaces the older (obsolete) PickPhotoAsync.
    public Task<ReceiptPhotoResult> PickPhotoAsync() => RunPickerAsync(async () =>
    {
        var options = CreateOptions("Choose a receipt photo");
        options.SelectionLimit = 1;
        var picked = await MediaPicker.Default.PickPhotosAsync(options);
        return picked?.FirstOrDefault();
    });

    public void OpenAppSettings() => AppInfo.Current.ShowSettingsUI();

    private static MediaPickerOptions CreateOptions(string title) => new()
    {
        Title = title,
        MaximumWidth = MaxDimension,
        MaximumHeight = MaxDimension,
        CompressionQuality = JpegQuality,
        RotateImage = true   // phone photos come out the right way up
    };

    private static async Task<ReceiptPhotoResult> RunPickerAsync(Func<Task<FileResult?>> picker)
    {
        try
        {
            var photo = await picker();
            if (photo is null)
            {
                return ReceiptPhotoResult.Cancelled;
            }

            return new ReceiptPhotoResult(ReceiptPhotoStatus.Success, await CopyToAppStorageAsync(photo));
        }
        catch (PermissionException)
        {
            return new ReceiptPhotoResult(ReceiptPhotoStatus.PermissionDenied);
        }
        catch (FeatureNotSupportedException)
        {
            return new ReceiptPhotoResult(ReceiptPhotoStatus.NotSupported);
        }
        catch (OperationCanceledException)
        {
            return ReceiptPhotoResult.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ReceiptPhotoResult(ReceiptPhotoStatus.Failed, Error: ex.Message);
        }
    }

    // The picker's file may live in a temporary cache that Android clears, so keep our own copy
    // until it has been uploaded. SyncService deletes it after a successful upload.
    private static async Task<string> CopyToAppStorageAsync(FileResult photo)
    {
        var folder = Path.Combine(FileSystem.AppDataDirectory, "receipts");
        Directory.CreateDirectory(folder);

        var extension = photo.ContentType == "image/png" ? ".png" : ".jpg";
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}{extension}");

        await using var source = await photo.OpenReadAsync();
        await using var target = File.Create(path);
        await source.CopyToAsync(target);
        return path;
    }
}
