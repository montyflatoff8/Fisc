using FiscApp.Models.Api;
using FiscApp.Services.Interfaces;
using FiscApp.Services.Offline;
using FiscApp.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FiscApp.Tests;

/// <summary>
/// Feature 2: queuing changes offline and syncing them, with a fake local database and a
/// mocked API client. Covers merging queued changes, id swapping, and every failure path in
/// the proposal (401, 400/409, 404, connection lost mid-sync).
/// </summary>
public class SyncServiceTests : IDisposable
{
    private readonly FakeLocalTransactionStore _store = new FakeLocalTransactionStore();
    private readonly Mock<ITransactionApiClient> _api = new Mock<ITransactionApiClient>(MockBehavior.Strict);
    private readonly SyncService _sync;
    private readonly string _photoFolder = Path.Combine(Path.GetTempPath(), "FiscApp.Tests", Guid.NewGuid().ToString("N"));

    public SyncServiceTests()
    {
        _sync = new SyncService(_store, _api.Object, NullLogger<SyncService>.Instance);
        Directory.CreateDirectory(_photoFolder);
    }

    public void Dispose()
    {
        Directory.Delete(_photoFolder, recursive: true);
    }

    private string NewPhoto(string name = "receipt.jpg")
    {
        string path = Path.Combine(_photoFolder, name);
        File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xE0]);

        return path;
    }

    // ---------- Queuing and merging ----------

    [Fact]
    public async Task QueueCreate_GivesNegativeTemporaryIds()
    {
        int first = await _sync.QueueCreateAsync(Api.Write("A"));
        int second = await _sync.QueueCreateAsync(Api.Write("B"));

        Assert.Equal(-1, first);
        Assert.Equal(-2, second);
        Assert.Equal(2, await _sync.GetPendingCountAsync());
    }

    [Fact]
    public async Task CreateThenEditOffline_SendsOnePostWithLatestValues()
    {
        int tempId = await _sync.QueueCreateAsync(Api.Write("Coffe", 4m));
        await _sync.QueueUpdateAsync(tempId, Api.Write("Coffee", 4.50m));

        _api.Setup(a =>
                a.CreateAsync(It.Is<TransactionWriteDto>(d =>
                    d.Description == "Coffee" && d.Amount == 4.50m), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.Created(10, "Coffee"));

        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(1, result.Synced);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(10, result.NewIds[tempId]);
        _api.Verify(a =>
            a.CreateAsync(It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateThenDeleteOffline_LeavesNothingToSend()
    {
        int tempId = await _sync.QueueCreateAsync(Api.Write());
        await _sync.QueueReceiptUploadAsync(tempId, NewPhoto());

        await _sync.QueueDeleteAsync(tempId);

        Assert.Equal(0, await _sync.GetPendingCountAsync());
        Assert.Empty(Directory.GetFiles(_photoFolder));   // the unused photo is cleaned up
    }

    [Fact]
    public async Task EditAndThenDeleteSyncedTransaction_SendsOnlyTheDelete()
    {
        await _sync.QueueUpdateAsync(5, Api.Write("Edited"));
        await _sync.QueueDeleteAsync(5);

        PendingChange change = Assert.Single(_store.Changes);
        Assert.Equal(ChangeKind.Delete, change.Kind);
        Assert.Equal(5, change.TransactionId);
    }

    [Fact]
    public async Task NewerPhoto_ReplacesQueuedPhotoAndDeletesTheOldFile()
    {
        string oldPhoto = NewPhoto("old.jpg");
        string newPhoto = NewPhoto("new.jpg");

        await _sync.QueueReceiptUploadAsync(5, oldPhoto);
        await _sync.QueueReceiptUploadAsync(5, newPhoto);

        PendingChange change = Assert.Single(_store.Changes);
        Assert.Equal(newPhoto, change.ReceiptPath);
        Assert.False(File.Exists(oldPhoto));
        Assert.True(File.Exists(newPhoto));
    }

    // ---------- Syncing ----------

    [Fact]
    public async Task ReceiptForOfflineTransaction_IsUploadedWithTheRealId()
    {
        string photo = NewPhoto();
        int tempId = await _sync.QueueCreateAsync(Api.Write());
        await _sync.QueueReceiptUploadAsync(tempId, photo);

        _api.Setup(a =>
                a.CreateAsync(It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.Created(25));
        _api.Setup(a =>
                a.UploadReceiptAsync(25, It.IsAny<Stream>(), "image/jpeg", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.NoContent());

        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(2, result.Synced);
        Assert.Equal(0, result.Remaining);
        Assert.False(File.Exists(photo));   // uploaded, so the phone's copy is removed
        Assert.Equal(25, _sync.ResolveId(tempId));
    }

    [Fact]
    public async Task Duplicate409_MarksNeedsAttention_AndOtherChangesStillSync()
    {
        int duplicate = await _sync.QueueCreateAsync(Api.Write("Duplicate"));
        await _sync.QueueReceiptUploadAsync(duplicate, NewPhoto());
        await _sync.QueueDeleteAsync(8);

        _api.Setup(a =>
                a.CreateAsync(It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.CreateFailed(409, "A transaction with the same date, amount, and description already exists."));
        _api.Setup(a =>
                a.DeleteAsync(8, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.NoContent());

        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(1, result.NeedsAttention);
        Assert.Equal(1, result.Synced);   // the delete of 8
        Assert.Equal(2, result.Remaining); // the rejected create + its receipt (not sent out of order)
        PendingChange rejected = _store.Changes.Single(c =>
            c.Kind == ChangeKind.Create);
        Assert.Equal(ChangeStatus.NeedsAttention, rejected.Status);
        Assert.Contains("already exists", rejected.Error);
        _api.Verify(a =>
                a.UploadReceiptAsync(It.IsAny<int>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task EditingARejectedChange_PutsItBackToPending()
    {
        int tempId = await _sync.QueueCreateAsync(Api.Write("Duplicate"));
        _api.Setup(a =>
                a.CreateAsync(It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.CreateFailed(409));
        await _sync.SyncAsync();

        await _sync.QueueUpdateAsync(tempId, Api.Write("Not a duplicate now"));

        PendingChange change = Assert.Single(_store.Changes);
        Assert.Equal(ChangeStatus.Pending, change.Status);
        Assert.Null(change.Error);
    }

    [Fact]
    public async Task Unauthorized401_StopsAndKeepsEverything()
    {
        await _sync.QueueUpdateAsync(3, Api.Write("A"));
        await _sync.QueueUpdateAsync(4, Api.Write("B"));
        _api.Setup(a =>
                a.UpdateAsync(3, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.Status(401));

        SyncResult result = await _sync.SyncAsync();

        Assert.True(result.NeedsLogin);
        Assert.Equal(2, result.Remaining);
        _api.Verify(a =>
            a.UpdateAsync(4, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConnectionDropsMidSync_KeepsTheUnsentChanges()
    {
        await _sync.QueueUpdateAsync(3, Api.Write("A"));
        await _sync.QueueUpdateAsync(4, Api.Write("B"));
        await _sync.QueueUpdateAsync(5, Api.Write("C"));
        _api.Setup(a =>
                a.UpdateAsync(3, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.NoContent());
        _api.Setup(a =>
                a.UpdateAsync(4, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Network is unreachable"));

        SyncResult result = await _sync.SyncAsync();

        Assert.True(result.WentOffline);
        Assert.Equal(1, result.Synced);
        Assert.Equal([4, 5], _store.Changes.Select(c =>
            c.TransactionId));
    }

    [Fact]
    public async Task Timeout_CountsAsOffline()
    {
        await _sync.QueueUpdateAsync(3, Api.Write());
        _api.Setup(a =>
                a.UpdateAsync(3, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException());

        SyncResult result = await _sync.SyncAsync();

        Assert.True(result.WentOffline);
        Assert.Equal(1, result.Remaining);
    }

    [Fact]
    public async Task ServerError500_StopsAndKeepsTheChange()
    {
        await _sync.QueueUpdateAsync(3, Api.Write());
        _api.Setup(a =>
                a.UpdateAsync(3, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.Status(500));

        SyncResult result = await _sync.SyncAsync();

        Assert.True(result.ServerError);
        Assert.Equal(1, result.Remaining);
    }

    [Fact]
    public async Task UpdateOfTransactionDeletedOnServer_IsDropped()
    {
        await _sync.QueueUpdateAsync(3, Api.Write());
        await _sync.QueueReceiptUploadAsync(3, NewPhoto());
        _api.Setup(a =>
                a.UpdateAsync(3, It.IsAny<TransactionWriteDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.Status(404));

        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(2, result.RemovedOnServer);
        Assert.Equal(0, result.Remaining);
        Assert.Contains("deleted on the server", result.Summary);
    }

    [Fact]
    public async Task DeleteOfAlreadyDeletedTransaction_CountsAsSynced()
    {
        await _sync.QueueDeleteAsync(3);
        _api.Setup(a =>
                a.DeleteAsync(3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Api.Status(404));

        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(1, result.Synced);
        Assert.Equal(0, result.Remaining);
    }

    [Fact]
    public async Task MissingPhotoFile_MarksTheUploadNeedsAttention()
    {
        string photo = NewPhoto();
        await _sync.QueueReceiptUploadAsync(3, photo);
        File.Delete(photo);

        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(1, result.NeedsAttention);
        Assert.Contains("no longer on this phone", _store.Changes.Single().Error);
    }

    [Fact]
    public async Task Discard_RemovesEveryChangeForThatTransaction()
    {
        await _sync.QueueUpdateAsync(3, Api.Write());
        await _sync.QueueReceiptUploadAsync(3, NewPhoto());
        await _sync.QueueUpdateAsync(4, Api.Write());

        await _sync.DiscardAsync(3);

        Assert.Equal([4], _store.Changes.Select(c =>
            c.TransactionId));
    }

    [Fact]
    public async Task EmptyQueue_SyncsNothing()
    {
        SyncResult result = await _sync.SyncAsync();

        Assert.Equal(0, result.Synced);
        Assert.Equal("Nothing to sync.", result.Summary);
    }
}
