using System.Text.Json;
using FiscApp.Models.Api;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;
using SQLite;

namespace FiscApp.Services.Offline;

/// <summary>
/// SQLite (sqlite-net) implementation of ILocalTransactionStore: one database file in the app's
/// own storage with two tables, CachedTransactions and PendingChanges. The file path is passed
/// in (see MauiProgram), so tests can point it at a temporary file.
/// Registered as a SINGLETON: one connection for the whole app.
/// Every database call goes through RunAsync, the one place that catches and logs SQLite errors.
/// </summary>
public class SqliteLocalTransactionStore : ILocalTransactionStore
{
    private readonly string _databasePath;
    private readonly ILogger<SqliteLocalTransactionStore> _logger;
    private SQLiteAsyncConnection? _connection;

    public SqliteLocalTransactionStore(string databasePath, ILogger<SqliteLocalTransactionStore> logger)
    {
        _databasePath = databasePath;
        _logger = logger;
    }

    public async Task<IReadOnlyList<TransactionDto>> GetCachedTransactionsAsync()
    {
        IReadOnlyList<TransactionDto> cached = await RunAsync("read the offline cache", async db =>
        {
            List<CachedTransaction> rows = await db.Table<CachedTransaction>().ToListAsync();
            List<TransactionDto> transactions = rows
                .Select(row =>
                    JsonSerializer.Deserialize<TransactionDto>(row.Json, ApiJson.Options))
                .OfType<TransactionDto>()
                .ToList();

            return transactions;
        });

        return cached;
    }

    public async Task ReplaceCachedTransactionsAsync(IEnumerable<TransactionDto> transactions)
    {
        List<CachedTransaction> rows = transactions
            .Select(transaction =>
                new CachedTransaction { Id = transaction.Id, Json = JsonSerializer.Serialize(transaction, ApiJson.Options) })
            .ToList();

        await RunAsync("replace the offline cache", async db =>
        {
            // One database transaction: the cache is never left half old, half new.
            await db.RunInTransactionAsync(conn =>
            {
                conn.DeleteAll<CachedTransaction>();
                conn.InsertAll(rows);
            });

            return true;
        });
    }

    public async Task<List<PendingChange>> GetPendingChangesAsync()
    {
        List<PendingChange> changes = await RunAsync("read the sync queue", async db =>
        {
            List<PendingChange> ordered = await db.Table<PendingChange>()
                .OrderBy(change =>
                    change.Id)
                .ToListAsync();

            return ordered;
        });

        return changes;
    }

    public async Task AddPendingChangeAsync(PendingChange change)
    {
        await RunAsync("add to the sync queue", async db =>
        {
            int inserted = await db.InsertAsync(change);   // also fills in change.Id

            return inserted;
        });
    }

    public async Task UpdatePendingChangeAsync(PendingChange change)
    {
        await RunAsync("update the sync queue", async db =>
        {
            int updated = await db.UpdateAsync(change);

            return updated;
        });
    }

    public async Task RemovePendingChangeAsync(PendingChange change)
    {
        await RunAsync("remove from the sync queue", async db =>
        {
            int deleted = await db.DeleteAsync<PendingChange>(change.Id);

            return deleted;
        });
    }

    // For tests: release the database file so it can be deleted.
    public async Task CloseAsync()
    {
        if (_connection is not null)
        {
            await _connection.CloseAsync();
            _connection = null;
        }
    }

    // Opened on first use (not in the constructor), so app startup isn't slowed down.
    private async Task<SQLiteAsyncConnection> GetConnectionAsync()
    {
        if (_connection is null)
        {
            SQLiteAsyncConnection connection = new SQLiteAsyncConnection(_databasePath,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);

            // Creates the tables the first time; adds any new columns on later versions.
            await connection.CreateTableAsync<CachedTransaction>();
            await connection.CreateTableAsync<PendingChange>();

            _connection = connection;
            _logger.LogDebug("Opened the local database");
        }

        return _connection;
    }

    // Runs one database operation. SQLite errors (disk full, corrupt file, locked database) are
    // logged here and re-thrown: losing queued changes silently would be worse than failing.
    private async Task<T> RunAsync<T>(string operation, Func<SQLiteAsyncConnection, Task<T>> work)
    {
        T value;

        try
        {
            SQLiteAsyncConnection db = await GetConnectionAsync();
            value = await work(db);
        }
        catch (SQLiteException ex)
        {
            _logger.LogError(ex, "Local database failed to {Operation}", operation);
            throw;
        }

        return value;
    }
}
