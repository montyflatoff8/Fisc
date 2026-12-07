using FiscApi.Models;
using FiscApi.Repositories;

namespace FiscApi.Tests.Helpers;

/// <summary>
/// Test-only repository: keeps transactions in a list, so integration tests never touch the
/// real Data/transactions.json or SQL Server. Each test class gets its own instance.
/// </summary>
public class InMemoryTransactionRepository : ITransactionRepository
{
    private readonly List<Transaction> _transactions = new();
    private readonly Lock _lock = new();

    public Task<IReadOnlyList<Transaction>> GetAllAsync(CancellationToken cancellationToken)
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<Transaction>>(_transactions.Select(Copy).ToList());
    }

    public Task<Transaction?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        lock (_lock) return Task.FromResult(_transactions.Where(t => t.Id == id).Select(Copy).FirstOrDefault());
    }

    public Task<Transaction> AddAsync(Transaction transaction, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            transaction.Id = _transactions.Count == 0 ? 1 : _transactions.Max(t => t.Id) + 1;
            _transactions.Add(Copy(transaction));
            return Task.FromResult(transaction);
        }
    }

    public Task<bool> UpdateAsync(int id, Transaction transaction, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var existing = _transactions.FirstOrDefault(t => t.Id == id);
            if (existing is null) return Task.FromResult(false);

            existing.Date = transaction.Date;
            existing.Amount = transaction.Amount;
            existing.Type = transaction.Type;
            existing.Category = transaction.Category;
            existing.Description = transaction.Description;
            existing.Notes = transaction.Notes;
            return Task.FromResult(true);
        }
    }

    public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        lock (_lock) return Task.FromResult(_transactions.RemoveAll(t => t.Id == id) > 0);
    }

    public Task<bool> SetReceiptAsync(int id, string? contentType, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var existing = _transactions.FirstOrDefault(t => t.Id == id);
            if (existing is null) return Task.FromResult(false);

            existing.HasReceipt = contentType is not null;
            existing.ReceiptContentType = contentType;
            return Task.FromResult(true);
        }
    }

    // Copies, so a caller changing a returned object can't change what's "stored".
    private static Transaction Copy(Transaction t) => new()
    {
        Id = t.Id,
        CreatedAt = t.CreatedAt,
        Date = t.Date,
        Amount = t.Amount,
        Type = t.Type,
        Category = t.Category,
        Description = t.Description,
        Notes = t.Notes,
        HasReceipt = t.HasReceipt,
        ReceiptContentType = t.ReceiptContentType
    };
}
