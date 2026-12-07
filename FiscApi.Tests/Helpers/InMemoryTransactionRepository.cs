using FiscApi.Models;
using FiscApi.Repositories;

namespace FiscApi.Tests.Helpers;

/// <summary>
/// Test-only repository: keeps transactions in a list, so integration tests never touch the
/// real Data/transactions.json or SQL Server. Each test class gets its own instance.
/// </summary>
public class InMemoryTransactionRepository : ITransactionRepository
{
    private readonly List<Transaction> _transactions = new List<Transaction>();
    private readonly Lock _lock = new Lock();

    public Task<IReadOnlyList<Transaction>> GetAllAsync(CancellationToken cancellationToken)
    {
        List<Transaction> copies;
        lock (_lock)
        {
            copies = _transactions.Select(Copy).ToList();
        }

        return Task.FromResult<IReadOnlyList<Transaction>>(copies);
    }

    public Task<Transaction?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        Transaction? copy;
        lock (_lock)
        {
            copy = _transactions
                .Where(t =>
                    t.Id == id)
                .Select(Copy)
                .FirstOrDefault();
        }

        return Task.FromResult(copy);
    }

    public Task<Transaction> AddAsync(Transaction transaction, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            transaction.Id = _transactions.Count == 0
                ? 1
                : _transactions.Max(t =>
                    t.Id) + 1;
            _transactions.Add(Copy(transaction));
        }

        return Task.FromResult(transaction);
    }

    public Task<bool> UpdateAsync(int id, Transaction transaction, CancellationToken cancellationToken)
    {
        bool updated = false;
        lock (_lock)
        {
            Transaction? existing = _transactions.FirstOrDefault(t =>
                t.Id == id);
            if (existing is not null)
            {
                existing.Date = transaction.Date;
                existing.Amount = transaction.Amount;
                existing.Type = transaction.Type;
                existing.Category = transaction.Category;
                existing.Description = transaction.Description;
                existing.Notes = transaction.Notes;
                updated = true;
            }
        }

        return Task.FromResult(updated);
    }

    public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        bool deleted;
        lock (_lock)
        {
            deleted = _transactions.RemoveAll(t =>
                t.Id == id) > 0;
        }

        return Task.FromResult(deleted);
    }

    public Task<bool> SetReceiptAsync(int id, string? contentType, CancellationToken cancellationToken)
    {
        bool found = false;
        lock (_lock)
        {
            Transaction? existing = _transactions.FirstOrDefault(t =>
                t.Id == id);
            if (existing is not null)
            {
                existing.HasReceipt = contentType is not null;
                existing.ReceiptContentType = contentType;
                found = true;
            }
        }

        return Task.FromResult(found);
    }

    // Copies, so a caller changing a returned object can't change what's "stored".
    private static Transaction Copy(Transaction t)
    {
        Transaction copy = new Transaction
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

        return copy;
    }
}
