using System.Text.Json;
using FiscApi.Models;

namespace FiscApi.Repositories;

/// <summary>
/// Stores transactions in Data/transactions.json under the content root.
/// Registered as a SINGLETON so every request shares the same lock (see _lock).
/// </summary>
public class JsonTransactionRepository : ITransactionRepository
{
    private readonly string _filePath;

    // One lock for the whole file: only one request may read or write it at a time.
    private readonly SemaphoreSlim _lock = new(1, 1);

    // camelCase so the file matches the API's JSON; indented so it's readable.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, // matches the API's JSON
        WriteIndented = true // makes it readable
    };

    /// <summary>
    /// Takes the IWebHostEnvironment to find the content root, then 
    /// creates a Data folder if it doesn't exist and sets the file 
    /// path to Data/transactions.json.
    /// </summary>
    /// <param name="environment"></param>
    public JsonTransactionRepository(IWebHostEnvironment environment)
    {
        var dataFolder = Path.Combine(environment.ContentRootPath, "Data");
        Directory.CreateDirectory(dataFolder);   // no-op if it already exists
        _filePath = Path.Combine(dataFolder, "transactions.json");
    }

    /// <summary>
    /// Gets all transactions.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns a list of all transactions.</returns>
    public async Task<IReadOnlyList<Transaction>> GetAllAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return await ReadAllAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Gets a transaction by its id.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns the transaction if found, otherwise null.</returns>
    public async Task<Transaction?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var transactions = await ReadAllAsync(cancellationToken);
            return transactions.FirstOrDefault(t => t.Id == id);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Adds a new transaction. The Id is assigned automatically, and CreatedAt is set to the current time.
    /// </summary>
    /// <param name="transaction"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns the added transaction.</returns>
    public async Task<Transaction> AddAsync(Transaction transaction, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var transactions = await ReadAllAsync(cancellationToken);

            // Id assigned inside the lock, so two simultaneous POSTs can't get the same id.
            transaction.Id = transactions.Count == 0 ? 1 : transactions.Max(t => t.Id) + 1;

            transactions.Add(transaction);
            await WriteAllAsync(transactions, cancellationToken);
            return transaction;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Updates an existing transaction. 
    /// The Id and CreatedAt fields are preserved from the stored record, 
    /// and cannot be changed by the update.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="transaction"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns true if the transaction was updated, otherwise false.</returns>
    public async Task<bool> UpdateAsync(int id, Transaction transaction, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var transactions = await ReadAllAsync(cancellationToken);
            var index = transactions.FindIndex(t => t.Id == id);
            if (index == -1)
            {
                return false;
            }

            // Server-controlled fields come from the stored record, never from the update.
            transaction.Id = id;
            transaction.CreatedAt = transactions[index].CreatedAt;
            // The receipt is changed only through SetReceiptAsync, never by a normal edit.
            transaction.HasReceipt = transactions[index].HasReceipt;
            transaction.ReceiptContentType = transactions[index].ReceiptContentType;

            transactions[index] = transaction;
            await WriteAllAsync(transactions, cancellationToken);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Deletes a transaction by its id. 
    /// Returns true if the transaction was found and deleted, otherwise false.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns true if the transaction was found and deleted, otherwise false.</returns>
    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var transactions = await ReadAllAsync(cancellationToken);
            var removed = transactions.RemoveAll(t => t.Id == id);
            if (removed == 0)
            {
                return false;
            }

            await WriteAllAsync(transactions, cancellationToken);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Records that a receipt was saved (contentType) or removed (null).
    /// </summary>
    /// <returns>Returns false if no transaction has this id.</returns>
    public async Task<bool> SetReceiptAsync(int id, string? contentType, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var transactions = await ReadAllAsync(cancellationToken);
            var transaction = transactions.FirstOrDefault(t => t.Id == id);
            if (transaction is null)
            {
                return false;
            }

            transaction.HasReceipt = contentType is not null;
            transaction.ReceiptContentType = contentType;
            await WriteAllAsync(transactions, cancellationToken);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    // ---- Private helpers: only called from inside the lock above. ----

    // A missing or empty file is treated as "no transactions yet", not an error.
    private async Task<List<Transaction>> ReadAllAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new List<Transaction>();
        }

        var json = await File.ReadAllTextAsync(_filePath, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new List<Transaction>();
        }

        return JsonSerializer.Deserialize<List<Transaction>>(json, JsonOptions) ?? new List<Transaction>();
    }

    // Write to a temp file first, then swap it in. If anything fails mid-write,
    // the real file is untouched and only the .tmp file is affected.
    private async Task WriteAllAsync(List<Transaction> transactions, CancellationToken cancellationToken)
    {
        var tempPath = _filePath + ".tmp";

        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, transactions, JsonOptions, cancellationToken);
        }

        File.Move(tempPath, _filePath, overwrite: true);
    }
}
