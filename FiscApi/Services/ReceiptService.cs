using FiscApi.Configuration;
using FiscApi.Models;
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
        ReceiptUploadResult result;
        Transaction? transaction = await _repository.GetByIdAsync(transactionId, cancellationToken);

        if (transaction is null)
        {
            _logger.LogWarning("Receipt upload failed: transaction {TransactionId} not found", transactionId);
            result = new ReceiptUploadResult(ReceiptUploadOutcome.NotFound);
        }
        else
        {
            result = await ValidateAndSaveAsync(transactionId, content, contentType, cancellationToken);
        }

        return result;
    }

    public async Task<ReceiptFile?> GetAsync(int transactionId, CancellationToken cancellationToken)
    {
        ReceiptFile? receipt = null;
        Transaction? transaction = await _repository.GetByIdAsync(transactionId, cancellationToken);

        if (transaction is not null && transaction.HasReceipt && transaction.ReceiptContentType is not null)
        {
            Stream? stream = _storage.OpenRead(transactionId);
            if (stream is not null)
            {
                receipt = new ReceiptFile(stream, transaction.ReceiptContentType);
            }
            else
            {
                _logger.LogWarning("Transaction {TransactionId} is marked as having a receipt but the file is missing", transactionId);
            }
        }

        return receipt;
    }

    public async Task<ServiceOutcome> DeleteAsync(int transactionId, CancellationToken cancellationToken)
    {
        ServiceOutcome outcome = ServiceOutcome.NotFound;
        Transaction? transaction = await _repository.GetByIdAsync(transactionId, cancellationToken);

        if (transaction is not null && transaction.HasReceipt)
        {
            await _repository.SetReceiptAsync(transactionId, null, cancellationToken);
            _storage.Delete(transactionId);

            _logger.LogInformation("Removed receipt for transaction {TransactionId}", transactionId);
            outcome = ServiceOutcome.Success;
        }
        else
        {
            _logger.LogWarning("Receipt delete failed: transaction {TransactionId} has no receipt", transactionId);
        }

        return outcome;
    }

    // The transaction exists: check the file, then save it and mark the transaction.
    private async Task<ReceiptUploadResult> ValidateAndSaveAsync(int transactionId, Stream content,
        string? contentType, CancellationToken cancellationToken)
    {
        ReceiptUploadResult result;

        // Read the file into memory once: it's at most MaxBytes, and the signature check needs
        // the first bytes before anything is written to disk.
        using MemoryStream buffer = new();
        await content.CopyToAsync(buffer, cancellationToken);
        Span<byte> bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        Span<byte> header = bytes[..Math.Min(bytes.Length, ReceiptRules.SignatureLength)];

        string? error = ReceiptRules.Validate(contentType, buffer.Length, header, _options.MaxBytes);

        if (error is not null)
        {
            _logger.LogWarning("Receipt upload rejected for transaction {TransactionId}: {Reason}", transactionId, error);
            result = new ReceiptUploadResult(ReceiptUploadOutcome.Invalid, error);
        }
        else
        {
            string normalizedType = ReceiptRules.NormalizeContentType(contentType)!;
            buffer.Position = 0;
            await _storage.SaveAsync(transactionId, buffer, normalizedType, cancellationToken);

            bool marked = await _repository.SetReceiptAsync(transactionId, normalizedType, cancellationToken);
            if (marked)
            {
                // Size only - never the image or its contents.
                _logger.LogInformation("Saved receipt for transaction {TransactionId} ({Bytes} bytes)", transactionId, buffer.Length);
                result = new ReceiptUploadResult(ReceiptUploadOutcome.Success);
            }
            else
            {
                // Deleted between the check and now: don't leave an orphaned image.
                _logger.LogWarning("Transaction {TransactionId} was deleted during receipt upload", transactionId);
                _storage.Delete(transactionId);
                result = new ReceiptUploadResult(ReceiptUploadOutcome.NotFound);
            }
        }

        return result;
    }
}
