using FiscApi.Configuration;
using FiscApi.Repositories;
using Microsoft.Extensions.Options;

namespace FiscApi.Services;

/// <summary>
/// Checks receipt uploads against ReceiptRules, saves the image through IReceiptStorage, and
/// records HasReceipt on the transaction through ITransactionRepository.
/// </summary>
public class ReceiptService : IReceiptService
{
    private readonly ITransactionRepository _repository;
    private readonly IReceiptStorage _storage;
    private readonly ReceiptOptions _options;
    private readonly ILogger<ReceiptService> _logger;

    public ReceiptService(ITransactionRepository repository, IReceiptStorage storage,
        IOptions<ReceiptOptions> options, ILogger<ReceiptService> logger)
    {
        _repository = repository;
        _storage = storage;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ReceiptUploadResult> UploadAsync(int transactionId, Stream content, long length,
        string? contentType, CancellationToken cancellationToken)
    {
        if (await _repository.GetByIdAsync(transactionId, cancellationToken) is null)
        {
            _logger.LogWarning("Receipt upload failed: transaction {TransactionId} not found", transactionId);
            return new ReceiptUploadResult(ReceiptUploadOutcome.NotFound);
        }

        // Read the file into memory once: it's at most MaxBytes, and the signature check needs
        // the first bytes before anything is written to disk.
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        var header = bytes[..Math.Min(bytes.Length, ReceiptRules.SignatureLength)];

        var error = ReceiptRules.Validate(contentType, buffer.Length, header, _options.MaxBytes);
        if (error is not null)
        {
            _logger.LogWarning("Receipt upload rejected for transaction {TransactionId}: {Reason}", transactionId, error);
            return new ReceiptUploadResult(ReceiptUploadOutcome.Invalid, error);
        }

        var normalizedType = ReceiptRules.NormalizeContentType(contentType)!;
        buffer.Position = 0;
        await _storage.SaveAsync(transactionId, buffer, normalizedType, cancellationToken);

        if (!await _repository.SetReceiptAsync(transactionId, normalizedType, cancellationToken))
        {
            // Deleted between the check above and now: don't leave an orphaned image.
            _storage.Delete(transactionId);
            return new ReceiptUploadResult(ReceiptUploadOutcome.NotFound);
        }

        // Size only - never the image or its contents.
        _logger.LogInformation("Saved receipt for transaction {TransactionId} ({Bytes} bytes)", transactionId, buffer.Length);
        return new ReceiptUploadResult(ReceiptUploadOutcome.Success);
    }

    public async Task<ReceiptFile?> GetAsync(int transactionId, CancellationToken cancellationToken)
    {
        var transaction = await _repository.GetByIdAsync(transactionId, cancellationToken);
        if (transaction is null || !transaction.HasReceipt || transaction.ReceiptContentType is null)
        {
            return null;
        }

        var stream = _storage.OpenRead(transactionId);
        return stream is null ? null : new ReceiptFile(stream, transaction.ReceiptContentType);
    }

    public async Task<ServiceOutcome> DeleteAsync(int transactionId, CancellationToken cancellationToken)
    {
        var transaction = await _repository.GetByIdAsync(transactionId, cancellationToken);
        if (transaction is null || !transaction.HasReceipt)
        {
            return ServiceOutcome.NotFound;
        }

        await _repository.SetReceiptAsync(transactionId, null, cancellationToken);
        _storage.Delete(transactionId);

        _logger.LogInformation("Removed receipt for transaction {TransactionId}", transactionId);
        return ServiceOutcome.Success;
    }
}
