namespace FiscApi.Services;

/// <summary>
/// Where receipt image files live. The service depends on this interface only, so tests can
/// use a temporary folder and the storage could move (e.g. to cloud blobs) without other changes.
/// One image per transaction id.
/// </summary>
public interface IReceiptStorage
{
    // Saves (or replaces) the image for this transaction.
    Task SaveAsync(int transactionId, Stream content, string contentType, CancellationToken cancellationToken);

    // Opens the image for reading, or null if there isn't one. The caller disposes the stream.
    Stream? OpenRead(int transactionId);

    // Removes the image if there is one. Never throws for "not found".
    void Delete(int transactionId);
}
