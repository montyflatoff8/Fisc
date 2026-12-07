using FiscApi.Data;
using FiscApi.Models;
using Microsoft.EntityFrameworkCore;

namespace FiscApi.Repositories;

/// <summary>
/// Stores transactions in SQL Server through EF Core. Same interface as
/// JsonTransactionRepository, so the service and controller don't change at all.
/// Registered as SCOPED because FiscDbContext is scoped (one per HTTP request).
/// Save failures are logged here and re-thrown; Program.cs's exception handler turns them into a 500.
/// </summary>
public class SqlTransactionRepository : ITransactionRepository
{
    private readonly FiscDbContext _context;
    private readonly ILogger<SqlTransactionRepository> _logger;

    public SqlTransactionRepository(FiscDbContext context, ILogger<SqlTransactionRepository> logger)
    {
        _context = context;
        _logger = logger;
    }

    // AsNoTracking: read-only queries, so EF doesn't need to watch these objects for changes.
    public async Task<IReadOnlyList<Transaction>> GetAllAsync(CancellationToken cancellationToken)
    {
        List<Transaction> transactions = await _context.Transactions
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return transactions;
    }

    public async Task<Transaction?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        Transaction? transaction = await _context.Transactions
            .AsNoTracking()
            .FirstOrDefaultAsync(t =>
                t.Id == id, cancellationToken);

        return transaction;
    }

    public async Task<Transaction> AddAsync(Transaction transaction, CancellationToken cancellationToken)
    {
        // Id = 0 tells SQL Server to generate it (IDENTITY column), instead of the JSON max+1 trick.
        transaction.Id = 0;
        _context.Transactions.Add(transaction);
        await SaveAsync("add a transaction", cancellationToken);

        return transaction;
    }

    public async Task<bool> UpdateAsync(int id, Transaction transaction, CancellationToken cancellationToken)
    {
        bool updated = false;

        // Tracked load: EF compares the old and new values and only UPDATEs what changed.
        Transaction? existing = await _context.Transactions.FirstOrDefaultAsync(t =>
            t.Id == id, cancellationToken);
        if (existing is not null)
        {
            // Copy client-settable fields only. Id and CreatedAt stay as stored (same rule as JSON).
            existing.Date = transaction.Date;
            existing.Amount = transaction.Amount;
            existing.Type = transaction.Type;
            existing.Category = transaction.Category;
            existing.Description = transaction.Description;
            existing.Notes = transaction.Notes;

            await SaveAsync("update a transaction", cancellationToken);
            updated = true;
        }

        return updated;
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        bool deleted = false;
        Transaction? transaction = await _context.Transactions.FindAsync([id], cancellationToken);

        if (transaction is not null)
        {
            _context.Transactions.Remove(transaction);
            await SaveAsync("delete a transaction", cancellationToken);
            deleted = true;
        }

        return deleted;
    }

    public async Task<bool> SetReceiptAsync(int id, string? contentType, CancellationToken cancellationToken)
    {
        bool found = false;
        Transaction? existing = await _context.Transactions.FirstOrDefaultAsync(t =>
            t.Id == id, cancellationToken);

        if (existing is not null)
        {
            existing.HasReceipt = contentType is not null;
            existing.ReceiptContentType = contentType;
            await SaveAsync("update a receipt flag", cancellationToken);
            found = true;
        }

        return found;
    }

    // The one place writes reach the database, so the one place their failures are logged.
    private async Task SaveAsync(string operation, CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Database failed to {Operation}", operation);
            throw;
        }
    }
}
