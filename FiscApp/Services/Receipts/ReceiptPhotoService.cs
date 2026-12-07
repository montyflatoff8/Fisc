using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace FiscApp.Services.Receipts;

/// <summary>
/// MAUI implementation of IReceiptPhotoService: MediaPicker for the camera and gallery,
/// Permissions for the camera permission. Every photo is shrunk to at most 1600 px and
/// compressed to JPEG by MediaPicker itself (.NET 10), so uploads stay well under the
/// API's 5 MB limit, then copied into the app's own folder.
/// Logs outcomes only - never file paths or image contents.
/// </summary>
public class ReceiptPhotoService : IReceiptPhotoService
{
    private const int MaxDimension = 1600;   // plenty to read a receipt
    private const int JpegQuality = 80;

    private readonly ILogger<ReceiptPhotoService> _logger;

    public ReceiptPhotoService(ILogger<ReceiptPhotoService> logger)
    {
        _logger = logger;
    }

    public bool IsCaptureSupported => MediaPicker.Default.IsCaptureSupported;

    public async Task<ReceiptPhotoResult> TakePhotoAsync()
    {
        ReceiptPhotoResult result;

        if (!IsCaptureSupported)
        {
            _logger.LogWarning("Take photo: this device has no camera");
            result = new ReceiptPhotoResult(ReceiptPhotoStatus.NotSupported);
        }
        else
        {
            PermissionStatus status = await RequestCameraPermissionAsync();

            if (status != PermissionStatus.Granted)
            {
                _logger.LogWarning("Take photo: camera permission is {Status}", status);
                result = new ReceiptPhotoResult(ReceiptPhotoStatus.PermissionDenied);
            }
            else
            {
                result = await RunPickerAsync("camera", () =>
                    MediaPicker.Default.CapturePhotoAsync(CreateOptions("Take a receipt photo")));
            }
        }

        return result;
    }

    // The Android photo picker needs no storage permission, so there's nothing to ask for here.
    // PickPhotosAsync with SelectionLimit = 1 replaces the older (obsolete) PickPhotoAsync.
    public async Task<ReceiptPhotoResult> PickPhotoAsync()
    {
        ReceiptPhotoResult result = await RunPickerAsync("gallery", async () =>
        {
            MediaPickerOptions options = CreateOptions("Choose a receipt photo");
            options.SelectionLimit = 1;
            List<FileResult>? picked = await MediaPicker.Default.PickPhotosAsync(options);
            FileResult? first = picked?.FirstOrDefault();

            return first;
        });

        return result;
    }

    public void OpenAppSettings()
    {
        _logger.LogInformation("Opening app settings so the user can allow the camera");
        AppInfo.Current.ShowSettingsUI();
    }

    // Ask the first time; if the user said no before, Android won't show the prompt again.
    private async Task<PermissionStatus> RequestCameraPermissionAsync()
    {
        PermissionStatus status = PermissionStatus.Unknown;

        try
        {
            status = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (status != PermissionStatus.Granted)
            {
                status = await Permissions.RequestAsync<Permissions.Camera>();
            }
        }
        catch (PermissionException ex)
        {
            // e.g. the permission is missing from AndroidManifest.xml: treat it as denied.
            _logger.LogError(ex, "Camera permission check failed");
            status = PermissionStatus.Denied;
        }

        return status;
    }

    private static MediaPickerOptions CreateOptions(string title)
    {
        MediaPickerOptions options = new MediaPickerOptions
        {
            Title = title,
            MaximumWidth = MaxDimension,
            MaximumHeight = MaxDimension,
            CompressionQuality = JpegQuality,
            RotateImage = true   // phone photos come out the right way up
        };

        return options;
    }

    // Runs the camera or gallery and turns every outcome (including the user backing out)
    // into a ReceiptPhotoResult. source is "camera" or "gallery", for the logs.
    private async Task<ReceiptPhotoResult> RunPickerAsync(string source, Func<Task<FileResult?>> picker)
    {
        ReceiptPhotoResult result;

        try
        {
            FileResult? photo = await picker();

            if (photo is null)
            {
                _logger.LogDebug("Receipt photo from {Source} cancelled", source);
                result = ReceiptPhotoResult.Cancelled;
            }
            else
            {
                string path = await CopyToAppStorageAsync(photo);
                _logger.LogInformation("Receipt photo from {Source} saved on the phone", source);
                result = new ReceiptPhotoResult(ReceiptPhotoStatus.Success, path);
            }
        }
        catch (PermissionException ex)
        {
            _logger.LogWarning(ex, "Receipt photo from {Source}: permission denied", source);
            result = new ReceiptPhotoResult(ReceiptPhotoStatus.PermissionDenied);
        }
        catch (FeatureNotSupportedException ex)
        {
            _logger.LogWarning(ex, "Receipt photo from {Source}: not supported on this device", source);
            result = new ReceiptPhotoResult(ReceiptPhotoStatus.NotSupported);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogDebug(ex, "Receipt photo from {Source} cancelled", source);
            result = ReceiptPhotoResult.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogError(ex, "Receipt photo from {Source} failed", source);
            result = new ReceiptPhotoResult(ReceiptPhotoStatus.Failed, Error: "The photo couldn't be saved. Please try again.");
        }

        return result;
    }

    // The picker's file may live in a temporary cache that Android clears, so keep our own copy
    // until it has been uploaded. SyncService deletes it after a successful upload.
    // File errors are caught and logged by RunPickerAsync.
    private static async Task<string> CopyToAppStorageAsync(FileResult photo)
    {
        string folder = Path.Combine(FileSystem.AppDataDirectory, "receipts");
        Directory.CreateDirectory(folder);

        string extension = photo.ContentType == "image/png"
            ? ".png"
            : ".jpg";
        string path = Path.Combine(folder, $"{Guid.NewGuid():N}{extension}");

        await using Stream source = await photo.OpenReadAsync();
        await using FileStream target = File.Create(path);
        await source.CopyToAsync(target);

        return path;
    }
}
