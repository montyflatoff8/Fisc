using FiscApp.Models;
using FiscApp.Services.Offline;
using FiscApp.Tests.Helpers;
using Moq;
using FiscApp.Services.Interfaces;

namespace FiscApp.Tests;

/// <summary>
/// What the list shows while offline: the cached API list with queued changes applied on top.
/// </summary>
public class LocalViewTests
{
    private readonly FakeLocalTransactionStore _store = new();
    private readonly SyncService _sync;

    public LocalViewTests()
    {
        _sync = new SyncService(_store, new Mock<ITransactionApiClient>(MockBehavior.Strict).Object);
    }

    [Fact]
    public async Task Online_ListFromServerIsSavedAsTheCache()
    {
        await _sync.GetLocalTransactionsAsync([Api.Dto(1), Api.Dto(2, "Lunch")]);

        var offline = await _sync.GetLocalTransactionsAsync(fromServer: null);

        Assert.Equal(2, offline.Count);
        Assert.All(offline, t => Assert.Equal(SyncState.Synced, t.State));
    }

    [Fact]
    public async Task Offline_CreatedTransactionShowsAsPendingWithTemporaryId()
    {
        await _sync.GetLocalTransactionsAsync([Api.Dto(1)]);
        var tempId = await _sync.QueueCreateAsync(Api.Write("Taxi", 18m));

        var list = await _sync.GetLocalTransactionsAsync(fromServer: null);

        var taxi = Assert.Single(list, t => t.Transaction.Id == tempId);
        Assert.Equal("Taxi", taxi.Transaction.Description);
        Assert.Equal(SyncState.Pending, taxi.State);
    }

    [Fact]
    public async Task Offline_EditShowsNewValuesAndKeepsReceiptFlag()
    {
        await _sync.GetLocalTransactionsAsync([Api.Dto(1, "Coffee", 4m, hasReceipt: true)]);
        await _sync.QueueUpdateAsync(1, Api.Write("Coffee and cake", 9m));

        var edited = Assert.Single(await _sync.GetLocalTransactionsAsync(fromServer: null));

        Assert.Equal("Coffee and cake", edited.Transaction.Description);
        Assert.Equal(9m, edited.Transaction.Amount);
        Assert.True(edited.Transaction.HasReceipt);
        Assert.Equal(SyncState.Pending, edited.State);
    }

    [Fact]
    public async Task Offline_DeletedTransactionIsHidden()
    {
        await _sync.GetLocalTransactionsAsync([Api.Dto(1), Api.Dto(2, "Lunch")]);
        await _sync.QueueDeleteAsync(1);

        var list = await _sync.GetLocalTransactionsAsync(fromServer: null);

        Assert.Equal([2], list.Select(t => t.Transaction.Id));
    }

    [Fact]
    public void QueuedPhotoShowsAsLocalReceipt_AndRemovedReceiptIsCleared()
    {
        PendingChange[] queue =
        [
            new() { Id = 1, Kind = ChangeKind.UploadReceipt, TransactionId = 1, ReceiptPath = "photo.jpg" },
            new() { Id = 2, Kind = ChangeKind.DeleteReceipt, TransactionId = 2 }
        ];

        var list = SyncService.ApplyPendingChanges([Api.Dto(1), Api.Dto(2, "Lunch", hasReceipt: true)], queue);

        Assert.Equal("photo.jpg", list.Single(t => t.Transaction.Id == 1).LocalReceiptPath);
        Assert.False(list.Single(t => t.Transaction.Id == 2).Transaction.HasReceipt);
    }

    [Fact]
    public void RejectedChangeShowsNeedsAttentionWithItsError()
    {
        PendingChange[] queue =
        [
            new() { Id = 1, Kind = ChangeKind.Update, TransactionId = 1, Status = ChangeStatus.NeedsAttention,
                    Error = "Duplicate", PayloadJson = """{"date":"2026-11-02T00:00:00","amount":4.5,"type":"Expense","description":"Coffee"}""" }
        ];

        var item = Assert.Single(SyncService.ApplyPendingChanges([Api.Dto(1)], queue));

        Assert.Equal(SyncState.NeedsAttention, item.State);
        Assert.Equal("Duplicate", item.Error);
    }
}
