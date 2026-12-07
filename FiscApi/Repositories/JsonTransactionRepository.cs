using System.Text.Json;
using FiscApi.Models;

namespace FiscApi.Repositories;

/// <summary>
/// Stores transactions in Data/transactions.json under the content root.
/// Registered as a SINGLETON so every request shares the same lock (see _lock).
/// File and JSON errors are logged in ReadAllAsync/WriteAllAsync and re-thrown, so
/// Program.cs's exception handler turns them into a 500.
/// </summary>
public class JsonTransactionRepository : ITransactionRepository
{
    private readonly string _filePath;
    private readonly ILogger<JsonTransactionRepository> _logger;

    // One lock for the whole file: only one request may read or write it at a time.
    private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

    // camelCase so the file matches the API's JSON; indented so it's readable.
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, // matches the API's JSON
        WriteIndented = true // makes it readable
    };

    /// <summary>
    /// Takes the IWebHostEnvironment to find the content root, then
    /// creates a Data folder if it doesn't exist and sets the file
    /// path to Data/transactions.json.
    /// </summary>
    public JsonTransactionRepository(IWebHostEnvironment environment, ILogger<JsonTransactionRepository> logger)
    {
        _logger = logger;
        string dataFolder = Path.Combine(environment.ContentRootPath, "Data");
        Directory.CreateDirectory(dataFolder);   // no-op if it already exists
        _filePath = Path.Combine(dataFolder, "transactions.json");
    }

    /// <summary>
    /// Gets all transactions.
    /// </summary>
    /// <returns>Returns a list of all transactions.</returns>
    public async Task<IReadOnlyList<Transaction>> GetAllAsync(CancellationToken cancellationToken)
    {
        List<Transaction> transactions;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            transactions = await ReadAllAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        return transactions;
    }

    /// <summary>
    /// Gets a transaction by its id.
    /// </summary>
    /// <returns>Returns the transaction if found, otherwise null.</returns>
    public async Task<Transaction?> GetByIdAsync(int id, CancellationToken cancellationToken)
    {
        Transaction? transaction;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            List<Transaction> transactions = await ReadAllAsync(cancellationToken);
            transaction = transactions.FirstOrDefault(t =>
                t.Id == id);
        }
        finally
        {
            _lock.Release();
        }

        return transaction;
    }

    /// <summary>
    /// Adds a new transaction. The Id is assigned automatically.
    /// </summary>
    /// <returns>Returns the added transaction.</returns>
    public async Task<Transaction> AddAsync(Transaction transaction, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            List<Transaction> transactions = await ReadAllAsync(cancellationToken);

            // Id assigned inside the lock, so two simultaneous POSTs can't get the same id.
            transaction.Id = transactions.Count == 0
                ? 1
                : transactions.Max(t =>
                    t.Id) + 1;

            transactions.Add(transaction);
            await WriteAllAsync(transactions, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        return transaction;
    }

    /// <summary>
    /// Updates an existing transaction.
    /// The Id and CreatedAt fields are preserved from the stored record,
    /// and cannot be changed by the update.
    /// </summary>
    /// <returns>Returns true if the transaction was updated, otherwise false.</returns>
    public async Task<bool> UpdateAsync(int id, Transaction transaction, CancellationToken cancellationToken)
    {
        bool updated = false;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            List<Transaction> transactions = await ReadAllAsync(cancellationToken);
            int index = transactions.FindIndex(t =>
                t.Id == id);

            if (index != -1)
            {
                // Server-controlled fields come from the stored record, never from the update.
                transaction.Id = id;
                transaction.CreatedAt = transactions[index].CreatedAt;
                // The receipt is changed only through SetReceiptAsync, never by a normal edit.
                transaction.HasReceipt = transactions[index].HasReceipt;
                transaction.ReceiptContentType = transactions[index].ReceiptContentType;

                transactions[index] = transaction;
                await WriteAllAsync(transactions, cancellationToken);
                updated = true;
            }
        }
        finally
        {
            _lock.Release();
        }

        return updated;
    }

    /// <summary>
    /// Deletes a transaction by its id.
    /// </summary>
    /// <returns>Returns true if the transaction was found and deleted, otherwise false.</returns>
    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken)
    {
        bool deleted = false;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            List<Transaction> transactions = await ReadAllAsync(cancellationToken);
            int removed = transactions.RemoveAll(t =>
                t.Id == id);

            if (removed > 0)
            {
                await WriteAllAsync(transactions, cancellationToken);
                deleted = true;
            }
        }
        finally
        {
            _lock.Release();
        }

        return deleted;
    }

    /// <summary>
    /// Records that a receipt was saved (contentType) or removed (null).
    /// </summary>
    /// <returns>Returns false if no transaction has this id.</returns>
    public async Task<bool> SetReceiptAsync(int id, string? contentType, CancellationToken cancellationToken)
    {
        bool found = false;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            List<Transaction> transactions = await ReadAllAsync(cancellationToken);
            Transaction? transaction = transactions.FirstOrDefault(t =>
                t.Id == id);

            if (transaction is not null)
            {
                transaction.HasReceipt = contentType is not null;
                transaction.ReceiptContentType = contentType;
                await WriteAllAsync(transactions, cancellationToken);
                found = true;
            }
        }
        finally
        {
            _lock.Release();
        }

        return found;
    }

    // ---- Private helpers: only called from inside the lock above. ----

    // A missing or empty file is treated as "no transactions yet", not an error.
    private async Task<List<Transaction>> ReadAllAsync(CancellationToken cancellationToken)
    {
        List<Transaction> transactions = new List<Transaction>();

        try
        {
            if (File.Exists(_filePath))
            {
                string json = await File.ReadAllTextAsync(_filePath, cancellationToken);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    transactions = JsonSerializer.Deserialize<List<Transaction>>(json, JsonOptions) ?? new List<Transaction>();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(ex, "Couldn't read the transactions file");
            throw;
        }

        return transactions;
    }

    // Write to a temp file first, then swap it in. If anything fails mid-write,
    // the real file is untouched and only the .tmp file is affected.
    private async Task WriteAllAsync(List<Transaction> transactions, CancellationToken cancellationToken)
    {
        string tempPath = _filePath + ".tmp";

        try
        {
            await using (FileStream stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, transactions, JsonOptions, cancellationToken);
            }

            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Couldn't save the transactions file");
            throw;
        }
    }
}
