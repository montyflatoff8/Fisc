using FiscApi.DTOs;
using FiscApi.Models;
using FiscApi.Repositories;

namespace FiscApi.Services;

/// <summary>
/// Business rules for transactions. Depends on ITransactionRepository (never a concrete repository).
/// Logs ids, types and counts only: descriptions, notes and amounts are the user's private data.
/// </summary>
public class TransactionService : ITransactionService
{
    private readonly ITransactionRepository _repository;
    private readonly IReceiptStorage _receipts;

    // ILogger<T> is provided by DI automatically; T sets the log "category" (FiscApi.Services.TransactionService).
    private readonly ILogger<TransactionService> _logger;

    public TransactionService(ITransactionRepository repository, IReceiptStorage receipts, ILogger<TransactionService> logger)
    {
        _repository = repository;
        _receipts = receipts;
        _logger = logger;
    }

    public async Task<IReadOnlyList<TransactionResponse>> GetAllAsync(
        string? type, string? category, CancellationToken cancellationToken)
    {
        IEnumerable<Transaction> transactions = await _repository.GetAllAsync(cancellationToken);

        // Each filter is optional and case-insensitive ("expense" matches "Expense").
        if (!string.IsNullOrWhiteSpace(type))
        {
            transactions = transactions.Where(t =>
                string.Equals(t.Type, type.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            transactions = transactions.Where(t =>
                string.Equals(t.Category, category.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        // Newest first, same order as the FiscApp home page.
        List<TransactionResponse> responses = transactions
            .OrderByDescending(t =>
                t.Date)
            .Select(t =>
                t.ToResponse())
            .ToList();
        _logger.LogDebug("Returning {Count} transactions", responses.Count);

        return responses;
    }

    public async Task<TransactionResponse?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        Transaction? transaction = await _repository.GetByIdAsync(id, cancellationToken);
        if (transaction is null)
        {
            _logger.LogDebug("Transaction {TransactionId} not found", id);
        }

        TransactionResponse? response = transaction?.ToResponse();

        return response;
    }

    public async Task<ServiceResult<TransactionResponse>> CreateAsync(
        TransactionRequest request, CancellationToken cancellationToken)
    {
        ServiceResult<TransactionResponse> result;
        Transaction transaction = request.ToModel();
        ApplyIncomeRule(transaction);

        // BUSINESS RULE: no duplicate (same date, amount, and description).
        IReadOnlyList<Transaction> existing = await _repository.GetAllAsync(cancellationToken);
        if (IsDuplicate(existing, transaction, excludeId: null))
        {
            _logger.LogWarning("Create rejected: duplicate transaction on {Date:yyyy-MM-dd}", transaction.Date);
            result = ServiceResult<TransactionResponse>.Duplicate();
        }
        else
        {
            // Server-controlled field: set here, never from the request.
            transaction.CreatedAt = DateTime.UtcNow;

            Transaction saved = await _repository.AddAsync(transaction, cancellationToken);
            _logger.LogInformation("Created transaction {TransactionId} ({Type})", saved.Id, saved.Type);
            result = ServiceResult<TransactionResponse>.Success(saved.ToResponse());
        }

        return result;
    }

    public async Task<ServiceOutcome> UpdateAsync(
        int id, TransactionRequest request, CancellationToken cancellationToken)
    {
        ServiceOutcome outcome;
        IReadOnlyList<Transaction> existing = await _repository.GetAllAsync(cancellationToken);
        Transaction transaction = request.ToModel();
        ApplyIncomeRule(transaction);

        // 404 takes priority over 409: you can't conflict with yourself if you don't exist.
        if (!existing.Any(t =>
                t.Id == id))
        {
            _logger.LogWarning("Update failed: transaction {TransactionId} not found", id);
            outcome = ServiceOutcome.NotFound;
        }
        // Exclude this transaction itself, so saving it unchanged isn't flagged as a duplicate.
        else if (IsDuplicate(existing, transaction, excludeId: id))
        {
            _logger.LogWarning("Update rejected: transaction {TransactionId} would duplicate another", id);
            outcome = ServiceOutcome.Duplicate;
        }
        else if (!await _repository.UpdateAsync(id, transaction, cancellationToken))
        {
            _logger.LogWarning("Update failed: transaction {TransactionId} not found", id);
            outcome = ServiceOutcome.NotFound;
        }
        else
        {
            _logger.LogInformation("Updated transaction {TransactionId}", id);
            outcome = ServiceOutcome.Success;
        }

        return outcome;
    }

    public async Task<ServiceOutcome> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        ServiceOutcome outcome;
        bool deleted = await _repository.DeleteAsync(id, cancellationToken);

        if (deleted)
        {
            // A deleted transaction's receipt photo goes with it.
            _receipts.Delete(id);

            _logger.LogInformation("Deleted transaction {TransactionId}", id);
            outcome = ServiceOutcome.Success;
        }
        else
        {
            _logger.LogWarning("Delete failed: transaction {TransactionId} not found", id);
            outcome = ServiceOutcome.NotFound;
        }

        return outcome;
    }

    // ---- Business rules ----

    // Duplicate = same calendar day, same amount, same description (ignoring case/extra spaces).
    private static bool IsDuplicate(IEnumerable<Transaction> existing, Transaction candidate, int? excludeId)
    {
        bool duplicate = existing.Any(t =>
            t.Id != excludeId &&
            t.Date.Date == candidate.Date.Date &&
            t.Amount == candidate.Amount &&
            string.Equals(t.Description.Trim(), candidate.Description.Trim(), StringComparison.OrdinalIgnoreCase));

        return duplicate;
    }

    // Matches FiscApp: income never has a budget category (budgets only track spending).
    private static void ApplyIncomeRule(Transaction transaction)
    {
        if (transaction.Type == "Income")
        {
            transaction.Category = null;
        }
    }
}
