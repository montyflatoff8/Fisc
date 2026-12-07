using System.Net.Http.Headers;

namespace FiscApi.Tests.Helpers;

/// <summary>Small, valid image files and a helper to send them like FiscApp does.</summary>
public static class TestImages
{
    // A real 1x1 PNG.
    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    // Starts with the JPEG signature (FF D8 FF), which is all the API checks.
    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    // Plain text pretending to be a JPEG.
    public static readonly byte[] NotAnImage = "this is not an image"u8.ToArray();

    /// <summary>multipart/form-data with one part named "file", the same shape FiscApp sends.</summary>
    public static MultipartFormDataContent Form(byte[] bytes, string contentType, string fileName = "receipt.jpg")
    {
        ByteArrayContent file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        MultipartFormDataContent form = new MultipartFormDataContent { { file, "file", fileName } };

        return form;
    }
}
