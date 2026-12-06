using System.Text.Json;
using FiscApp.Models.Api;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;
using SQLite;

namespace FiscApp.Services.Offline;

/// <summary>
/// SQLite (sqlite-net) implementation of ILocalTransactionStore: one database file in the app's
/// own storage with two tables, CachedTransactions and PendingChanges. The file path is passed
/// in (see MauiProgram), so tests can point it at a temporary file.
/// Registered as a SINGLETON: one connection for the whole app.
/// </summary>
public class SqliteLocalTransactionStore : ILocalTransactionStore
{
    private readonly string _databasePath;
    private SQLiteAsyncConnection? _connection;

    public SqliteLocalTransactionStore(string databasePath)
    {
        _databasePath = databasePath;
    }

    // Opened on first use (not in the constructor), so app startup isn't slowed down.
    private async Task<SQLiteAsyncConnection> GetConnectionAsync()
    {
        if (_connection is not null)
        {
            return _connection;
        }

        var connection = new SQLiteAsyncConnection(_databasePath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);

        // Creates the tables the first time; adds any new columns on later versions.
        await connection.CreateTableAsync<CachedTransaction>();
        await connection.CreateTableAsync<PendingChange>();

        _connection = connection;
        return connection;
    }

    public async Task<IReadOnlyList<TransactionDto>> GetCachedTransactionsAsync()
    {
        var db = await GetConnectionAsync();
        var rows = await db.Table<CachedTransaction>().ToListAsync();
        return rows
            .Select(r => JsonSerializer.Deserialize<TransactionDto>(r.Json, ApiJson.Options))
            .OfType<TransactionDto>()
            .ToList();
    }

    public async Task ReplaceCachedTransactionsAsync(IEnumerable<TransactionDto> transactions)
    {
        var db = await GetConnectionAsync();
        var rows = transactions
            .Select(t => new CachedTransaction { Id = t.Id, Json = JsonSerializer.Serialize(t, ApiJson.Options) })
            .ToList();

        // One database transaction: the cache is never left half old, half new.
        await db.RunInTransactionAsync(conn =>
        {
            conn.DeleteAll<CachedTransaction>();
            conn.InsertAll(rows);
        });
    }

    public async Task<List<PendingChange>> GetPendingChangesAsync()
    {
        var db = await GetConnectionAsync();
        return await db.Table<PendingChange>().OrderBy(c => c.Id).ToListAsync();
    }

    public async Task AddPendingChangeAsync(PendingChange change)
    {
        var db = await GetConnectionAsync();
        await db.InsertAsync(change);   // fills in change.Id
    }

    public async Task UpdatePendingChangeAsync(PendingChange change)
    {
        var db = await GetConnectionAsync();
        await db.UpdateAsync(change);
    }

    public async Task RemovePendingChangeAsync(PendingChange change)
    {
        var db = await GetConnectionAsync();
        await db.DeleteAsync<PendingChange>(change.Id);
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
}
