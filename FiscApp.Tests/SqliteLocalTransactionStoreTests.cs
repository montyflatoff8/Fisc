using FiscApp.Services.Offline;
using FiscApp.Tests.Helpers;

namespace FiscApp.Tests;

/// <summary>
/// The real SQLite store against a temporary database file: checks the tables are created and
/// data survives closing and reopening the database (like restarting the app offline).
/// </summary>
public class SqliteLocalTransactionStoreTests : IAsyncLifetime
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"fisc-test-{Guid.NewGuid():N}.db3");
    private SqliteLocalTransactionStore _store = null!;

    public Task InitializeAsync()
    {
        _store = new SqliteLocalTransactionStore(_databasePath);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _store.CloseAsync();
        File.Delete(_databasePath);
    }

    [Fact]
    public async Task CachedTransactions_SurviveReopening()
    {
        await _store.ReplaceCachedTransactionsAsync([Api.Dto(1, "Coffee", 4.50m), Api.Dto(2, "Rent", 1234.56m, hasReceipt: true)]);
        await _store.CloseAsync();

        _store = new SqliteLocalTransactionStore(_databasePath);
        var cached = await _store.GetCachedTransactionsAsync();

        Assert.Equal(2, cached.Count);
        var rent = cached.Single(t => t.Id == 2);
        Assert.Equal(1234.56m, rent.Amount);   // money keeps its exact value
        Assert.True(rent.HasReceipt);
    }

    [Fact]
    public async Task ReplaceCache_RemovesOldRows()
    {
        await _store.ReplaceCachedTransactionsAsync([Api.Dto(1), Api.Dto(2)]);

        await _store.ReplaceCachedTransactionsAsync([Api.Dto(3)]);

        Assert.Equal([3], (await _store.GetCachedTransactionsAsync()).Select(t => t.Id));
    }

    [Fact]
    public async Task PendingChanges_KeepTheirOrderAndCanBeUpdatedAndRemoved()
    {
        var first = new PendingChange { Kind = ChangeKind.Create, TransactionId = -1, PayloadJson = "{}" };
        var second = new PendingChange { Kind = ChangeKind.Delete, TransactionId = 7 };
        await _store.AddPendingChangeAsync(first);
        await _store.AddPendingChangeAsync(second);

        first.Status = ChangeStatus.NeedsAttention;
        first.Error = "Duplicate";
        await _store.UpdatePendingChangeAsync(first);
        await _store.RemovePendingChangeAsync(second);

        var change = Assert.Single(await _store.GetPendingChangesAsync());
        Assert.Equal(ChangeKind.Create, change.Kind);
        Assert.Equal(ChangeStatus.NeedsAttention, change.Status);
        Assert.Equal("Duplicate", change.Error);
    }

    [Fact]
    public async Task QueuedChanges_AreMergedInSqlite()
    {
        var sync = new SyncService(_store, new Moq.Mock<FiscApp.Services.Interfaces.ITransactionApiClient>().Object);

        var tempId = await sync.QueueCreateAsync(Api.Write("Taxi"));
        await sync.QueueUpdateAsync(tempId, Api.Write("Taxi home"));

        var change = Assert.Single(await _store.GetPendingChangesAsync());
        Assert.Contains("Taxi home", change.PayloadJson);
    }
}
