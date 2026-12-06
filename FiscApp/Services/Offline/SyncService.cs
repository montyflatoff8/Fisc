using System.Net.Http;
using System.Text.Json;
using FiscApp.Models;
using FiscApp.Models.Api;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;

namespace FiscApp.Services.Offline;

/// <summary>
/// Offline save and sync (Feature 2). Changes made while the API can't be reached go into a
/// queue in SQLite (ILocalTransactionStore) and are sent, oldest first, by SyncAsync.
///
/// Rules:
///   - Changes to the same transaction are merged before sending (create + edit = one POST).
///   - 400/409: that change is marked NeedsAttention and skipped; the rest still sync.
///   - 404: the transaction was deleted on the server, so its queued changes are dropped.
///   - 401, 5xx, or no connection: stop right away and keep everything that's left.
/// No MAUI types here, so FiscApp.Tests can test it on a PC with fakes.
/// </summary>
public class SyncService : ISyncService
{
    private readonly ILocalTransactionStore _store;
    private readonly ITransactionApiClient _api;

    // One sync at a time (e.g. "Sync now" tapped while an automatic sync is running).
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    // Also guards queue edits, so a change can't be added halfway through a sync.
    private readonly SemaphoreSlim _queueLock = new(1, 1);

    // Temporary id -> real id, for a form still holding the old id when its Create synced.
    private readonly Dictionary<int, int> _newIds = new();

    public SyncService(ILocalTransactionStore store, ITransactionApiClient api)
    {
        _store = store;
        _api = api;
    }

    public int ResolveId(int transactionId) =>
        _newIds.TryGetValue(transactionId, out var realId) ? realId : transactionId;

    public async Task<int> GetPendingCountAsync() => (await _store.GetPendingChangesAsync()).Count;

    // ---------- Queuing changes (merging with what's already queued) ----------

    public Task<int> QueueCreateAsync(TransactionWriteDto transaction) => WithQueueLockAsync(async () =>
    {
        var queue = await _store.GetPendingChangesAsync();

        // Temporary ids count down from -1, so they never clash with the API's ids (1, 2, 3...).
        var tempId = Math.Min(0, queue.Select(c => c.TransactionId).DefaultIfEmpty(0).Min()) - 1;

        await _store.AddPendingChangeAsync(NewChange(ChangeKind.Create, tempId, Serialize(transaction)));
        return tempId;
    });

    public Task QueueUpdateAsync(int transactionId, TransactionWriteDto transaction) => WithQueueLockAsync(async () =>
    {
        var id = ResolveId(transactionId);
        var queue = await _store.GetPendingChangesAsync();

        // Still waiting to be created, or already has a queued edit: just replace its values.
        // Editing a rejected change counts as fixing it, so it goes back to Pending.
        var existing = queue.FirstOrDefault(c =>
            c.TransactionId == id && c.Kind is ChangeKind.Create or ChangeKind.Update);
        if (existing is not null)
        {
            existing.PayloadJson = Serialize(transaction);
            existing.Status = ChangeStatus.Pending;
            existing.Error = null;
            await _store.UpdatePendingChangeAsync(existing);
            return true;
        }

        await _store.AddPendingChangeAsync(NewChange(ChangeKind.Update, id, Serialize(transaction)));
        return true;
    });

    public Task QueueDeleteAsync(int transactionId) => WithQueueLockAsync(async () =>
    {
        var id = ResolveId(transactionId);
        var queue = await _store.GetPendingChangesAsync();

        // Every earlier change to it is now pointless.
        await RemoveChangesAsync(queue.Where(c => c.TransactionId == id));

        // Created offline and never synced: the API has never heard of it, so nothing to send.
        if (id > 0)
        {
            await _store.AddPendingChangeAsync(NewChange(ChangeKind.Delete, id));
        }

        return true;
    });

    public Task QueueReceiptUploadAsync(int transactionId, string filePath) => WithQueueLockAsync(async () =>
    {
        var id = ResolveId(transactionId);
        var queue = await _store.GetPendingChangesAsync();

        // A newer photo replaces any queued one (and any queued "remove receipt").
        await RemoveChangesAsync(
            queue.Where(c => c.TransactionId == id && c.Kind is ChangeKind.UploadReceipt or ChangeKind.DeleteReceipt),
            keepFile: filePath);

        var change = NewChange(ChangeKind.UploadReceipt, id);
        change.ReceiptPath = filePath;
        await _store.AddPendingChangeAsync(change);
        return true;
    });

    public Task QueueReceiptDeleteAsync(int transactionId) => WithQueueLockAsync(async () =>
    {
        var id = ResolveId(transactionId);
        var queue = await _store.GetPendingChangesAsync();

        await RemoveChangesAsync(queue.Where(c =>
            c.TransactionId == id && c.Kind is ChangeKind.UploadReceipt or ChangeKind.DeleteReceipt));

        if (id > 0)
        {
            await _store.AddPendingChangeAsync(NewChange(ChangeKind.DeleteReceipt, id));
        }

        return true;
    });

    public Task DiscardAsync(int transactionId) => WithQueueLockAsync(async () =>
    {
        var id = ResolveId(transactionId);
        var queue = await _store.GetPendingChangesAsync();
        await RemoveChangesAsync(queue.Where(c => c.TransactionId == id));
        return true;
    });

    // ---------- What the list shows ----------

    public async Task<IReadOnlyList<LocalTransaction>> GetLocalTransactionsAsync(IReadOnlyList<TransactionDto>? fromServer)
    {
        if (fromServer is not null)
        {
            await _store.ReplaceCachedTransactionsAsync(fromServer);
        }

        var server = fromServer ?? await _store.GetCachedTransactionsAsync();
        var queue = await _store.GetPendingChangesAsync();
        return ApplyPendingChanges(server, queue);
    }

    /// <summary>
    /// The server's list with every queued change applied on top, newest first. Public and
    /// static so tests can check it directly.
    /// </summary>
    public static IReadOnlyList<LocalTransaction> ApplyPendingChanges(
        IEnumerable<TransactionDto> server, IEnumerable<PendingChange> queue)
    {
        var byId = server.ToDictionary(t => t.Id, t => new LocalTransaction(t));

        foreach (var change in queue.OrderBy(c => c.Id))
        {
            var state = change.Status == ChangeStatus.NeedsAttention ? SyncState.NeedsAttention : SyncState.Pending;
            byId.TryGetValue(change.TransactionId, out var current);

            switch (change.Kind)
            {
                case ChangeKind.Create when change.PayloadJson is not null:
                    var created = Deserialize(change.PayloadJson);
                    byId[change.TransactionId] = new LocalTransaction(
                        ToDto(change.TransactionId, change.CreatedAtUtc, created, hasReceipt: false), state, change.Error);
                    break;

                case ChangeKind.Update when current is not null && change.PayloadJson is not null:
                    var updated = Deserialize(change.PayloadJson);
                    byId[change.TransactionId] = current with
                    {
                        Transaction = ToDto(current.Transaction.Id, current.Transaction.CreatedAt, updated, current.Transaction.HasReceipt),
                        State = Worst(current.State, state),
                        Error = change.Error ?? current.Error
                    };
                    break;

                case ChangeKind.Delete:
                    byId.Remove(change.TransactionId);
                    break;

                case ChangeKind.UploadReceipt when current is not null:
                    byId[change.TransactionId] = current with
                    {
                        LocalReceiptPath = change.ReceiptPath,
                        State = Worst(current.State, state),
                        Error = change.Error ?? current.Error
                    };
                    break;

                case ChangeKind.DeleteReceipt when current is not null:
                    byId[change.TransactionId] = current with
                    {
                        Transaction = current.Transaction with { HasReceipt = false },
                        LocalReceiptPath = null,
                        State = Worst(current.State, state)
                    };
                    break;
            }
        }

        return byId.Values.OrderByDescending(t => t.Transaction.Date).ToList();
    }

    // ---------- Sending the queue ----------

    public async Task<SyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        var result = new SyncResult();

        // Already syncing: don't start a second run; the first one will finish the queue.
        if (!await _syncLock.WaitAsync(0, cancellationToken))
        {
            result.Remaining = await GetPendingCountAsync();
            return result;
        }

        try
        {
            await _queueLock.WaitAsync(cancellationToken);
            try
            {
                await SendQueueAsync(result, cancellationToken);
                result.Remaining = (await _store.GetPendingChangesAsync()).Count;
                return result;
            }
            finally
            {
                _queueLock.Release();
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task SendQueueAsync(SyncResult result, CancellationToken cancellationToken)
    {
        var queue = await _store.GetPendingChangesAsync();

        // Transactions with a rejected change: their later changes wait too, so nothing is sent
        // out of order (e.g. a receipt for a transaction whose Create was rejected).
        var blocked = queue.Where(c => c.Status == ChangeStatus.NeedsAttention)
            .Select(c => c.TransactionId)
            .ToHashSet();

        foreach (var changeId in queue.Select(c => c.Id).ToList())
        {
            // Read it again: an earlier Create may have given it a real id, or a 404 earlier in
            // this run may have removed it.
            var change = (await _store.GetPendingChangesAsync()).FirstOrDefault(c => c.Id == changeId);
            if (change is null ||
                change.Status == ChangeStatus.NeedsAttention ||
                blocked.Contains(change.TransactionId) ||
                change.Kind != ChangeKind.Create && change.TransactionId < 0)
            {
                continue;
            }

            ApiResult apiResult;
            try
            {
                apiResult = await SendAsync(change, result, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException ||
                                       ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // Connection dropped mid-sync: stop here; this change and the rest stay queued.
                result.WentOffline = true;
                return;
            }

            if (apiResult.IsSuccess)
            {
                continue;   // SendAsync already removed it from the queue
            }

            if (apiResult.IsUnauthorized)
            {
                result.NeedsLogin = true;
                return;
            }

            if (apiResult.StatusCode >= 500)
            {
                result.ServerError = true;
                return;
            }

            if (apiResult.IsNotFound)
            {
                // Deleted on the server: nothing queued for it can succeed any more.
                var forThisTransaction = (await _store.GetPendingChangesAsync())
                    .Where(c => c.TransactionId == change.TransactionId).ToList();
                result.RemovedOnServer += forThisTransaction.Count;
                await RemoveChangesAsync(forThisTransaction);
                continue;
            }

            // 400 (invalid) or 409 (duplicate): the user has to fix it. Keep going with the rest.
            await MarkNeedsAttentionAsync(change, apiResult.ErrorMessage, result);
            blocked.Add(change.TransactionId);
        }
    }

    // Sends one change. On success it's removed from the queue (and for a Create, the new id
    // is copied onto every later change for that transaction).
    private async Task<ApiResult> SendAsync(PendingChange change, SyncResult result, CancellationToken cancellationToken)
    {
        switch (change.Kind)
        {
            case ChangeKind.Create:
            {
                var created = await _api.CreateAsync(Deserialize(change.PayloadJson!), cancellationToken);
                if (created.IsSuccess)
                {
                    await _store.RemovePendingChangeAsync(change);
                    await ReplaceTemporaryIdAsync(change.TransactionId, created.Value!.Id, result);
                    result.Synced++;
                }

                return created;
            }

            case ChangeKind.Update:
                return await CompleteAsync(change, result,
                    await _api.UpdateAsync(change.TransactionId, Deserialize(change.PayloadJson!), cancellationToken));

            case ChangeKind.Delete:
            {
                var deleted = await _api.DeleteAsync(change.TransactionId, cancellationToken);
                // 404 = already gone, which is what we wanted.
                return await CompleteAsync(change, result, deleted.IsNotFound ? ApiResult.Success(204) : deleted);
            }

            case ChangeKind.UploadReceipt:
            {
                if (change.ReceiptPath is null || !File.Exists(change.ReceiptPath))
                {
                    return ApiResult.Failure(400, new ApiProblem { Title = "The receipt photo is no longer on this phone." });
                }

                var contentType = change.ReceiptPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                ApiResult uploaded;
                await using (var image = File.OpenRead(change.ReceiptPath))
                {
                    uploaded = await _api.UploadReceiptAsync(change.TransactionId, image, contentType, cancellationToken);
                }

                return await CompleteAsync(change, result, uploaded);
            }

            case ChangeKind.DeleteReceipt:
            {
                var removed = await _api.DeleteReceiptAsync(change.TransactionId, cancellationToken);
                // 404 = no receipt there any more, which is what we wanted.
                return await CompleteAsync(change, result, removed.IsNotFound ? ApiResult.Success(204) : removed);
            }

            default:
                throw new InvalidOperationException($"Unknown change kind: {change.Kind}");
        }
    }

    private async Task<ApiResult> CompleteAsync(PendingChange change, SyncResult result, ApiResult apiResult)
    {
        if (apiResult.IsSuccess)
        {
            await RemoveChangesAsync([change]);
            result.Synced++;
        }

        return apiResult;
    }

    private async Task ReplaceTemporaryIdAsync(int tempId, int realId, SyncResult result)
    {
        _newIds[tempId] = realId;
        result.NewIds[tempId] = realId;

        foreach (var later in (await _store.GetPendingChangesAsync()).Where(c => c.TransactionId == tempId))
        {
            later.TransactionId = realId;
            await _store.UpdatePendingChangeAsync(later);
        }
    }

    private async Task MarkNeedsAttentionAsync(PendingChange change, string error, SyncResult result)
    {
        change.Status = ChangeStatus.NeedsAttention;
        change.Error = error;
        await _store.UpdatePendingChangeAsync(change);
        result.NeedsAttention++;
    }

    // ---------- Helpers ----------

    // Removes queue rows, and deletes the photo files they were holding on to (except keepFile).
    private async Task RemoveChangesAsync(IEnumerable<PendingChange> changes, string? keepFile = null)
    {
        foreach (var change in changes.ToList())
        {
            await _store.RemovePendingChangeAsync(change);
            if (change.ReceiptPath is not null && change.ReceiptPath != keepFile && File.Exists(change.ReceiptPath))
            {
                File.Delete(change.ReceiptPath);
            }
        }
    }

    private async Task<T> WithQueueLockAsync<T>(Func<Task<T>> action)
    {
        await _queueLock.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            _queueLock.Release();
        }
    }

    private static PendingChange NewChange(ChangeKind kind, int transactionId, string? payloadJson = null) => new()
    {
        Kind = kind,
        TransactionId = transactionId,
        PayloadJson = payloadJson,
        Status = ChangeStatus.Pending,
        CreatedAtUtc = DateTime.UtcNow
    };

    private static SyncState Worst(SyncState a, SyncState b) => (SyncState)Math.Max((int)a, (int)b);

    private static TransactionDto ToDto(int id, DateTime createdAt, TransactionWriteDto values, bool hasReceipt) =>
        new(id, createdAt, values.Date, values.Amount, values.Type, values.Category, values.Description, values.Notes, hasReceipt);

    private static string Serialize(TransactionWriteDto transaction) => JsonSerializer.Serialize(transaction, ApiJson.Options);

    private static TransactionWriteDto Deserialize(string json) =>
        JsonSerializer.Deserialize<TransactionWriteDto>(json, ApiJson.Options)
        ?? throw new InvalidOperationException("A queued change has no transaction data.");
}
