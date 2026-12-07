using FiscApp.Models.Api;
using FiscApp.Services.Interfaces;
using FiscApp.Services.Offline;
using FiscApp.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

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
        _store = OpenStore();

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _store.CloseAsync();
        File.Delete(_databasePath);
    }

    private SqliteLocalTransactionStore OpenStore()
    {
        SqliteLocalTransactionStore store = new SqliteLocalTransactionStore(_databasePath,
            NullLogger<SqliteLocalTransactionStore>.Instance);

        return store;
    }

    [Fact]
    public async Task CachedTransactions_SurviveReopening()
    {
        await _store.ReplaceCachedTransactionsAsync([Api.Dto(1, "Coffee", 4.50m), Api.Dto(2, "Rent", 1234.56m, hasReceipt: true)]);
        await _store.CloseAsync();

        _store = OpenStore();
        IReadOnlyList<TransactionDto> cached = await _store.GetCachedTransactionsAsync();

        Assert.Equal(2, cached.Count);
        TransactionDto rent = cached.Single(t =>
            t.Id == 2);
        Assert.Equal(1234.56m, rent.Amount);   // money keeps its exact value
        Assert.True(rent.HasReceipt);
    }

    [Fact]
    public async Task ReplaceCache_RemovesOldRows()
    {
        await _store.ReplaceCachedTransactionsAsync([Api.Dto(1), Api.Dto(2)]);

        await _store.ReplaceCachedTransactionsAsync([Api.Dto(3)]);

        IReadOnlyList<TransactionDto> cached = await _store.GetCachedTransactionsAsync();
        Assert.Equal([3], cached.Select(t =>
            t.Id));
    }

    [Fact]
    public async Task PendingChanges_KeepTheirOrderAndCanBeUpdatedAndRemoved()
    {
        PendingChange first = new PendingChange { Kind = ChangeKind.Create, TransactionId = -1, PayloadJson = "{}" };
        PendingChange second = new PendingChange { Kind = ChangeKind.Delete, TransactionId = 7 };
        await _store.AddPendingChangeAsync(first);
        await _store.AddPendingChangeAsync(second);

        first.Status = ChangeStatus.NeedsAttention;
        first.Error = "Duplicate";
        await _store.UpdatePendingChangeAsync(first);
        await _store.RemovePendingChangeAsync(second);

        PendingChange change = Assert.Single(await _store.GetPendingChangesAsync());
        Assert.Equal(ChangeKind.Create, change.Kind);
        Assert.Equal(ChangeStatus.NeedsAttention, change.Status);
        Assert.Equal("Duplicate", change.Error);
    }

    [Fact]
    public async Task QueuedChanges_AreMergedInSqlite()
    {
        SyncService sync = new SyncService(_store, new Mock<ITransactionApiClient>().Object, NullLogger<SyncService>.Instance);

        int tempId = await sync.QueueCreateAsync(Api.Write("Taxi"));
        await sync.QueueUpdateAsync(tempId, Api.Write("Taxi home"));

        PendingChange change = Assert.Single(await _store.GetPendingChangesAsync());
        Assert.Contains("Taxi home", change.PayloadJson);
    }
}
