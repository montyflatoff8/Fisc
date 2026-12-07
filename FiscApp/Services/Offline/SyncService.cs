using System.Net.Http;
using System.Text.Json;
using FiscApp.Models;
using FiscApp.Models.Api;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;
using Microsoft.Extensions.Logging;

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
/// Logs ids, counts and outcomes only - never descriptions, amounts or file paths.
/// </summary>
public class SyncService : ISyncService
{
    private readonly ILocalTransactionStore _store;
    private readonly ITransactionApiClient _api;
    private readonly ILogger<SyncService> _logger;

    // One sync at a time (e.g. "Sync now" tapped while an automatic sync is running).
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    // Also guards queue edits, so a change can't be added halfway through a sync.
    private readonly SemaphoreSlim _queueLock = new(1, 1);

    // Temporary id -> real id, for a form still holding the old id when its Create synced.
    private readonly Dictionary<int, int> _newIds = new();

    public SyncService(ILocalTransactionStore store, ITransactionApiClient api, ILogger<SyncService> logger)
    {
        _store = store;
        _api = api;
        _logger = logger;
    }

    public int ResolveId(int transactionId)
    {
        int resolved = _newIds.TryGetValue(transactionId, out int realId)
            ? realId
            : transactionId;

        return resolved;
    }

    public async Task<int> GetPendingCountAsync()
    {
        List<PendingChange> queue = await _store.GetPendingChangesAsync();

        return queue.Count;
    }

    // ---------- Queuing changes (merging with what's already queued) ----------

    public Task<int> QueueCreateAsync(TransactionWriteDto transaction)
    {
        Task<int> queued = WithQueueLockAsync(async () =>
        {
            List<PendingChange> queue = await _store.GetPendingChangesAsync();

            // Temporary ids count down from -1, so they never clash with the API's ids (1, 2, 3...).
            int lowestId = queue
                .Select(change =>
                    change.TransactionId)
                .DefaultIfEmpty(0)
                .Min();
            int tempId = Math.Min(0, lowestId) - 1;

            await _store.AddPendingChangeAsync(NewChange(ChangeKind.Create, tempId, Serialize(transaction)));
            _logger.LogInformation("Queued offline create as temporary transaction {TransactionId}", tempId);

            return tempId;
        });

        return queued;
    }

    public Task QueueUpdateAsync(int transactionId, TransactionWriteDto transaction)
    {
        Task queued = WithQueueLockAsync(async () =>
        {
            int id = ResolveId(transactionId);
            List<PendingChange> queue = await _store.GetPendingChangesAsync();

            // Still waiting to be created, or already has a queued edit: just replace its values.
            // Editing a rejected change counts as fixing it, so it goes back to Pending.
            PendingChange? existing = queue.FirstOrDefault(change =>
                change.TransactionId == id && change.Kind is ChangeKind.Create or ChangeKind.Update);

            if (existing is not null)
            {
                existing.PayloadJson = Serialize(transaction);
                existing.Status = ChangeStatus.Pending;
                existing.Error = null;
                await _store.UpdatePendingChangeAsync(existing);
                _logger.LogInformation("Merged offline edit into the queued {Kind} for transaction {TransactionId}", existing.Kind, id);
            }
            else
            {
                await _store.AddPendingChangeAsync(NewChange(ChangeKind.Update, id, Serialize(transaction)));
                _logger.LogInformation("Queued offline edit for transaction {TransactionId}", id);
            }

            return true;
        });

        return queued;
    }

    public Task QueueDeleteAsync(int transactionId)
    {
        Task queued = WithQueueLockAsync(async () =>
        {
            int id = ResolveId(transactionId);
            List<PendingChange> queue = await _store.GetPendingChangesAsync();

            // Every earlier change to it is now pointless.
            await RemoveChangesAsync(queue.Where(change =>
                change.TransactionId == id));

            // Created offline and never synced: the API has never heard of it, so nothing to send.
            if (id > 0)
            {
                await _store.AddPendingChangeAsync(NewChange(ChangeKind.Delete, id));
                _logger.LogInformation("Queued offline delete for transaction {TransactionId}", id);
            }
            else
            {
                _logger.LogInformation("Dropped unsynced transaction {TransactionId}; nothing to send", id);
            }

            return true;
        });

        return queued;
    }

    public Task QueueReceiptUploadAsync(int transactionId, string filePath)
    {
        Task queued = WithQueueLockAsync(async () =>
        {
            int id = ResolveId(transactionId);
            List<PendingChange> queue = await _store.GetPendingChangesAsync();

            // A newer photo replaces any queued one (and any queued "remove receipt").
            await RemoveChangesAsync(
                queue.Where(change =>
                    change.TransactionId == id && change.Kind is ChangeKind.UploadReceipt or ChangeKind.DeleteReceipt),
                keepFile: filePath);

            PendingChange upload = NewChange(ChangeKind.UploadReceipt, id);
            upload.ReceiptPath = filePath;
            await _store.AddPendingChangeAsync(upload);
            _logger.LogInformation("Queued receipt upload for transaction {TransactionId}", id);

            return true;
        });

        return queued;
    }

    public Task QueueReceiptDeleteAsync(int transactionId)
    {
        Task queued = WithQueueLockAsync(async () =>
        {
            int id = ResolveId(transactionId);
            List<PendingChange> queue = await _store.GetPendingChangesAsync();

            await RemoveChangesAsync(queue.Where(change =>
                change.TransactionId == id && change.Kind is ChangeKind.UploadReceipt or ChangeKind.DeleteReceipt));

            if (id > 0)
            {
                await _store.AddPendingChangeAsync(NewChange(ChangeKind.DeleteReceipt, id));
                _logger.LogInformation("Queued receipt removal for transaction {TransactionId}", id);
            }

            return true;
        });

        return queued;
    }

    public Task DiscardAsync(int transactionId)
    {
        Task discarded = WithQueueLockAsync(async () =>
        {
            int id = ResolveId(transactionId);
            List<PendingChange> queue = await _store.GetPendingChangesAsync();
            List<PendingChange> forThisTransaction = queue
                .Where(change =>
                    change.TransactionId == id)
                .ToList();

            await RemoveChangesAsync(forThisTransaction);
            _logger.LogInformation("Discarded {Count} queued changes for transaction {TransactionId}", forThisTransaction.Count, id);

            return true;
        });

        return discarded;
    }

    // ---------- What the list shows ----------

    public async Task<IReadOnlyList<LocalTransaction>> GetLocalTransactionsAsync(IReadOnlyList<TransactionDto>? fromServer)
    {
        if (fromServer is not null)
        {
            await _store.ReplaceCachedTransactionsAsync(fromServer);
            _logger.LogDebug("Saved {Count} transactions as the offline cache", fromServer.Count);
        }

        IReadOnlyList<TransactionDto> server = fromServer ?? await _store.GetCachedTransactionsAsync();
        List<PendingChange> queue = await _store.GetPendingChangesAsync();
        IReadOnlyList<LocalTransaction> local = ApplyPendingChanges(server, queue);

        return local;
    }

    /// <summary>
    /// The server's list with every queued change applied on top, newest first. Public and
    /// static so tests can check it directly.
    /// </summary>
    public static IReadOnlyList<LocalTransaction> ApplyPendingChanges(
        IEnumerable<TransactionDto> server, IEnumerable<PendingChange> queue)
    {
        Dictionary<int, LocalTransaction> byId = server.ToDictionary(
            transaction =>
                transaction.Id,
            transaction =>
                new LocalTransaction(transaction));

        IEnumerable<PendingChange> ordered = queue.OrderBy(change =>
            change.Id);

        foreach (PendingChange change in ordered)
        {
            SyncState state = change.Status == ChangeStatus.NeedsAttention
                ? SyncState.NeedsAttention
                : SyncState.Pending;
            byId.TryGetValue(change.TransactionId, out LocalTransaction? current);

            switch (change.Kind)
            {
                case ChangeKind.Create when change.PayloadJson is not null:
                    TransactionWriteDto created = Deserialize(change.PayloadJson);
                    byId[change.TransactionId] = new LocalTransaction(
                        ToDto(change.TransactionId, change.CreatedAtUtc, created, hasReceipt: false), state, change.Error);
                    break;

                case ChangeKind.Update when current is not null && change.PayloadJson is not null:
                    TransactionWriteDto updated = Deserialize(change.PayloadJson);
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

        List<LocalTransaction> newestFirst = byId.Values
            .OrderByDescending(local =>
                local.Transaction.Date)
            .ToList();

        return newestFirst;
    }

    // ---------- Sending the queue ----------

    public async Task<SyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        SyncResult result = new SyncResult();
        bool acquired = await _syncLock.WaitAsync(0, cancellationToken);

        if (acquired)
        {
            try
            {
                await _queueLock.WaitAsync(cancellationToken);
                try
                {
                    _logger.LogInformation("Sync started");
                    await SendQueueAsync(result, cancellationToken);
                    result.Remaining = (await _store.GetPendingChangesAsync()).Count;
                    _logger.LogInformation(
                        "Sync finished: {Synced} synced, {NeedsAttention} need attention, {RemovedOnServer} removed on server, {Remaining} remaining, stopped early {StoppedEarly}",
                        result.Synced, result.NeedsAttention, result.RemovedOnServer, result.Remaining, result.StoppedEarly);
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
        else
        {
            // Already syncing: don't start a second run; the first one will finish the queue.
            _logger.LogDebug("Sync skipped: another sync is already running");
            result.Remaining = await GetPendingCountAsync();
        }

        return result;
    }

    private async Task SendQueueAsync(SyncResult result, CancellationToken cancellationToken)
    {
        List<PendingChange> queue = await _store.GetPendingChangesAsync();

        // Transactions with a rejected change: their later changes wait too, so nothing is sent
        // out of order (e.g. a receipt for a transaction whose Create was rejected).
        HashSet<int> blocked = queue
            .Where(change =>
                change.Status == ChangeStatus.NeedsAttention)
            .Select(change =>
                change.TransactionId)
            .ToHashSet();

        List<int> changeIds = queue
            .Select(change =>
                change.Id)
            .ToList();

        int index = 0;
        bool stop = false;

        while (!stop && index < changeIds.Count)
        {
            int changeId = changeIds[index];
            index++;

            // Read it again: an earlier Create may have given it a real id, or a 404 earlier in
            // this run may have removed it.
            List<PendingChange> current = await _store.GetPendingChangesAsync();
            PendingChange? change = current.FirstOrDefault(candidate =>
                candidate.Id == changeId);

            if (CanSend(change, blocked))
            {
                stop = await SendAndHandleAsync(change!, blocked, result, cancellationToken);
            }
        }
    }

    // False for a change that's gone, rejected, blocked behind a rejected change, or still
    // waiting for its transaction's Create to give it a real id.
    private static bool CanSend(PendingChange? change, HashSet<int> blocked)
    {
        bool canSend = change is not null &&
            change.Status != ChangeStatus.NeedsAttention &&
            !blocked.Contains(change.TransactionId) &&
            !(change.Kind != ChangeKind.Create && change.TransactionId < 0);

        return canSend;
    }

    // Sends one change and reacts to the answer. Returns true when the whole sync must stop.
    private async Task<bool> SendAndHandleAsync(PendingChange change, HashSet<int> blocked, SyncResult result,
        CancellationToken cancellationToken)
    {
        bool stop = false;
        ApiResult? apiResult = null;

        try
        {
            apiResult = await SendAsync(change, result, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException ||
                                   ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Connection dropped mid-sync: stop here; this change and the rest stay queued.
            _logger.LogWarning(ex, "Sync stopped: the API couldn't be reached while sending a {Kind}", change.Kind);
            result.WentOffline = true;
            stop = true;
        }

        if (apiResult is not null && !apiResult.IsSuccess)
        {
            if (apiResult.IsUnauthorized)
            {
                _logger.LogWarning("Sync stopped: not logged in (401)");
                result.NeedsLogin = true;
                stop = true;
            }
            else if (apiResult.StatusCode >= 500)
            {
                _logger.LogError("Sync stopped: the API returned {StatusCode}", apiResult.StatusCode);
                result.ServerError = true;
                stop = true;
            }
            else if (apiResult.IsNotFound)
            {
                // Deleted on the server: nothing queued for it can succeed any more.
                List<PendingChange> forThisTransaction = (await _store.GetPendingChangesAsync())
                    .Where(queued =>
                        queued.TransactionId == change.TransactionId)
                    .ToList();
                result.RemovedOnServer += forThisTransaction.Count;
                await RemoveChangesAsync(forThisTransaction);
                _logger.LogWarning("Transaction {TransactionId} was deleted on the server; dropped {Count} queued changes",
                    change.TransactionId, forThisTransaction.Count);
            }
            else
            {
                // 400 (invalid) or 409 (duplicate): the user has to fix it. Keep going with the rest.
                await MarkNeedsAttentionAsync(change, apiResult.ErrorMessage, result);
                blocked.Add(change.TransactionId);
                _logger.LogWarning("Queued {Kind} for transaction {TransactionId} was rejected ({StatusCode}); needs attention",
                    change.Kind, change.TransactionId, apiResult.StatusCode);
            }
        }

        return stop;
    }

    // Sends one change. On success it's removed from the queue (and for a Create, the new id
    // is copied onto every later change for that transaction).
    private async Task<ApiResult> SendAsync(PendingChange change, SyncResult result, CancellationToken cancellationToken)
    {
        ApiResult apiResult;

        switch (change.Kind)
        {
            case ChangeKind.Create:
                ApiResult<TransactionDto> created = await _api.CreateAsync(Deserialize(change.PayloadJson!), cancellationToken);
                if (created.IsSuccess)
                {
                    await _store.RemovePendingChangeAsync(change);
                    await ReplaceTemporaryIdAsync(change.TransactionId, created.Value!.Id, result);
                    result.Synced++;
                }

                apiResult = created;
                break;

            case ChangeKind.Update:
                ApiResult updated = await _api.UpdateAsync(change.TransactionId, Deserialize(change.PayloadJson!), cancellationToken);
                apiResult = await CompleteAsync(change, result, updated);
                break;

            case ChangeKind.Delete:
                ApiResult deleted = await _api.DeleteAsync(change.TransactionId, cancellationToken);
                // 404 = already gone, which is what we wanted.
                ApiResult deleteOutcome = deleted.IsNotFound
                    ? ApiResult.Success(204)
                    : deleted;
                apiResult = await CompleteAsync(change, result, deleteOutcome);
                break;

            case ChangeKind.UploadReceipt:
                ApiResult uploaded = await UploadReceiptFileAsync(change, cancellationToken);
                apiResult = await CompleteAsync(change, result, uploaded);
                break;

            case ChangeKind.DeleteReceipt:
                ApiResult removed = await _api.DeleteReceiptAsync(change.TransactionId, cancellationToken);
                // 404 = no receipt there any more, which is what we wanted.
                ApiResult removeOutcome = removed.IsNotFound
                    ? ApiResult.Success(204)
                    : removed;
                apiResult = await CompleteAsync(change, result, removeOutcome);
                break;

            default:
                throw new InvalidOperationException($"Unknown change kind: {change.Kind}");
        }

        return apiResult;
    }

    // Reads the queued photo from the phone and uploads it. A missing or unreadable file comes
    // back as a 400-style failure, so the change is marked NeedsAttention instead of crashing the sync.
    private async Task<ApiResult> UploadReceiptFileAsync(PendingChange change, CancellationToken cancellationToken)
    {
        ApiResult uploaded;

        if (change.ReceiptPath is null || !File.Exists(change.ReceiptPath))
        {
            _logger.LogWarning("Queued receipt for transaction {TransactionId} is no longer on the phone", change.TransactionId);
            uploaded = ApiResult.Failure(400, new ApiProblem { Title = "The receipt photo is no longer on this phone." });
        }
        else
        {
            string contentType = change.ReceiptPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? "image/png"
                : "image/jpeg";

            try
            {
                await using (FileStream image = File.OpenRead(change.ReceiptPath))
                {
                    uploaded = await _api.UploadReceiptAsync(change.TransactionId, image, contentType, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not read the queued receipt for transaction {TransactionId}", change.TransactionId);
                uploaded = ApiResult.Failure(400, new ApiProblem { Title = "The receipt photo couldn't be read." });
            }
        }

        return uploaded;
    }

    private async Task<ApiResult> CompleteAsync(PendingChange change, SyncResult result, ApiResult apiResult)
    {
        if (apiResult.IsSuccess)
        {
            await RemoveChangesAsync(new List<PendingChange> { change });
            result.Synced++;
            _logger.LogDebug("Synced {Kind} for transaction {TransactionId}", change.Kind, change.TransactionId);
        }

        return apiResult;
    }

    private async Task ReplaceTemporaryIdAsync(int tempId, int realId, SyncResult result)
    {
        _newIds[tempId] = realId;
        result.NewIds[tempId] = realId;

        List<PendingChange> later = (await _store.GetPendingChangesAsync())
            .Where(change =>
                change.TransactionId == tempId)
            .ToList();

        foreach (PendingChange change in later)
        {
            change.TransactionId = realId;
            await _store.UpdatePendingChangeAsync(change);
        }

        _logger.LogInformation("Temporary transaction {TempId} synced as {TransactionId}", tempId, realId);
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
        List<PendingChange> toRemove = changes.ToList();

        foreach (PendingChange change in toRemove)
        {
            await _store.RemovePendingChangeAsync(change);

            if (change.ReceiptPath is not null && change.ReceiptPath != keepFile)
            {
                DeletePhotoFile(change.ReceiptPath);
            }
        }
    }

    private void DeletePhotoFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Degraded but still working: the queue is correct, only a stray photo remains.
            _logger.LogWarning(ex, "Could not delete a receipt photo that is no longer needed");
        }
    }

    private async Task<T> WithQueueLockAsync<T>(Func<Task<T>> action)
    {
        T value;

        await _queueLock.WaitAsync();
        try
        {
            value = await action();
        }
        finally
        {
            _queueLock.Release();
        }

        return value;
    }

    private static PendingChange NewChange(ChangeKind kind, int transactionId, string? payloadJson = null)
    {
        PendingChange change = new PendingChange
        {
            Kind = kind,
            TransactionId = transactionId,
            PayloadJson = payloadJson,
            Status = ChangeStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow
        };

        return change;
    }

    private static SyncState Worst(SyncState a, SyncState b)
    {
        SyncState worst = (SyncState)Math.Max((int)a, (int)b);

        return worst;
    }

    private static TransactionDto ToDto(int id, DateTime createdAt, TransactionWriteDto values, bool hasReceipt)
    {
        TransactionDto dto = new TransactionDto(id, createdAt, values.Date, values.Amount, values.Type, values.Category,
            values.Description, values.Notes, hasReceipt);

        return dto;
    }

    private static string Serialize(TransactionWriteDto transaction)
    {
        string json = JsonSerializer.Serialize(transaction, ApiJson.Options);

        return json;
    }

    // The JSON was written by Serialize above, so a parse failure means the queue row is corrupt:
    // that's a real bug, so it throws rather than being hidden.
    private static TransactionWriteDto Deserialize(string json)
    {
        TransactionWriteDto values = JsonSerializer.Deserialize<TransactionWriteDto>(json, ApiJson.Options)
            ?? throw new InvalidOperationException("A queued change has no transaction data.");

        return values;
    }
}
