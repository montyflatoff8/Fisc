namespace FiscApi.Services;

/// <summary>
/// Receipt photos for transactions (Feature 1). The controller depends on this interface only.
/// </summary>
public interface IReceiptService
{
    // Success, NotFound (no such transaction) or Invalid (with a message for the user).
    Task<ReceiptUploadResult> UploadAsync(int transactionId, Stream content, long length, string? contentType,
        CancellationToken cancellationToken);

    // The image and its content type, or null if the transaction or its receipt doesn't exist.
    Task<ReceiptFile?> GetAsync(int transactionId, CancellationToken cancellationToken);

    // Success, or NotFound if the transaction doesn't exist or has no receipt.
    Task<ServiceOutcome> DeleteAsync(int transactionId, CancellationToken cancellationToken);
}

public enum ReceiptUploadOutcome
{
    Success,
    NotFound,
    Invalid
}

public record ReceiptUploadResult(ReceiptUploadOutcome Outcome, string? Error = null);

// The caller (the controller) disposes Content.
public record ReceiptFile(Stream Content, string ContentType);
