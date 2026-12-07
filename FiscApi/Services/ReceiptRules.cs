namespace FiscApi.Services;

/// <summary>
/// Business rules for receipt uploads, kept in one static class so they're easy to unit test.
/// Only JPEG and PNG are accepted, and the file's first bytes must really be that format
/// (a renamed .exe with "image/jpeg" in its header is rejected).
/// Pure code: no I/O, so no logging or try/catch here. ReceiptService logs the outcome.
/// </summary>
public static class ReceiptRules
{
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";

    // How many bytes Validate needs to check the file signature.
    public const int SignatureLength = 8;

    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Returns null when the upload is acceptable, otherwise a message safe to show the user.
    /// The checks run in order and the first one that fails sets the message.
    /// </summary>
    /// <param name="contentType">The Content-Type of the uploaded file part.</param>
    /// <param name="length">The file size in bytes.</param>
    /// <param name="header">The first bytes of the file (at least SignatureLength if the file is that long).</param>
    /// <param name="maxBytes">The largest file allowed.</param>
    public static string? Validate(string? contentType, long length, ReadOnlySpan<byte> header, long maxBytes)
    {
        string? error = null;
        string? type = NormalizeContentType(contentType);

        if (length <= 0)
        {
            error = "The receipt file is empty.";
        }
        else if (length > maxBytes)
        {
            error = $"The receipt must be {maxBytes / (1024 * 1024)} MB or smaller.";
        }
        else if (type is null)
        {
            error = "The receipt must be a JPEG or PNG image.";
        }
        else
        {
            byte[] signature = type == Jpeg
                ? JpegSignature
                : PngSignature;

            if (!header.StartsWith(signature))
            {
                error = "The file content doesn't match its image type.";
            }
        }

        return error;
    }

    /// <summary>"image/jpeg", "image/jpg" or "image/png" (any case) to the stored form; anything else to null.</summary>
    public static string? NormalizeContentType(string? contentType)
    {
        string? normalized = contentType?.Trim().ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => Jpeg,
            "image/png" => Png,
            _ => null
        };

        return normalized;
    }

    public static string FileExtension(string contentType)
    {
        string extension = contentType == Png
            ? ".png"
            : ".jpg";

        return extension;
    }
}
