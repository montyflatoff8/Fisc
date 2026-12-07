namespace FiscApi.Configuration;

/// <summary>
/// Binds the "Receipts" section of appsettings.json: where receipt images are saved and how
/// big one may be. The app shrinks photos before uploading, so the limit is rarely reached.
/// </summary>
public class ReceiptOptions
{
    public const string SectionName = "Receipts";

    // Folder for the image files. A relative path is under the content root (the FiscApi folder).
    public string Folder { get; set; } = "Data/receipts";

    // 5 MB. Larger uploads are rejected with 400 (or 413 if they exceed the request limit).
    public long MaxBytes { get; set; } = 5 * 1024 * 1024;
}
