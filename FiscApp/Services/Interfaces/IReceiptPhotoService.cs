namespace FiscApp.Services.Interfaces;

/// <summary>
/// Taking or choosing a receipt photo (Feature 1). ViewModels use this instead of calling
/// MediaPicker and Permissions directly, so they can be tested without a device.
/// </summary>
public interface IReceiptPhotoService
{
    // False on devices with no camera (e.g. some emulators or desktops): hide "Take photo".
    bool IsCaptureSupported { get; }

    Task<ReceiptPhotoResult> TakePhotoAsync();

    Task<ReceiptPhotoResult> PickPhotoAsync();

    // Opens this app's page in the phone's Settings, so the user can turn the camera permission on.
    void OpenAppSettings();
}

public enum ReceiptPhotoStatus
{
    Success,
    Cancelled,          // the user backed out of the camera or picker: change nothing
    PermissionDenied,   // camera permission refused: explain why and offer Settings
    NotSupported,       // no camera on this device
    Failed              // anything else (e.g. the image couldn't be read)
}

/// <summary>
/// The outcome of taking or choosing a photo. On Success, FilePath is a JPEG copy in the
/// app's own storage that stays until it's uploaded (so it survives offline and app restarts).
/// </summary>
public record ReceiptPhotoResult(ReceiptPhotoStatus Status, string? FilePath = null, string? Error = null)
{
    public static ReceiptPhotoResult Cancelled { get; } = new(ReceiptPhotoStatus.Cancelled);
}
