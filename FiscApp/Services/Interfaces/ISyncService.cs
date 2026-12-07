using FiscApp.Models.Api;
using FiscApp.Services.Offline;

namespace FiscApp.Services.Interfaces;

/// <summary>
/// Offline save and sync (Feature 2). ViewModels queue changes here when the API can't be
/// reached, and call SyncAsync when it's back. Queued changes for the same transaction are
/// merged (e.g. create then edit offline = one POST with the latest values).
/// </summary>
public interface ISyncService
{
    Task<int> GetPendingCountAsync();

    // Saves a new transaction on the phone. Returns its temporary (negative) id.
    Task<int> QueueCreateAsync(TransactionWriteDto transaction);

    Task QueueUpdateAsync(int transactionId, TransactionWriteDto transaction);

    Task QueueDeleteAsync(int transactionId);

    // filePath is a photo in the app's storage; it's deleted after a successful upload.
    Task QueueReceiptUploadAsync(int transactionId, string filePath);

    Task QueueReceiptDeleteAsync(int transactionId);

    // Drops every queued change for this transaction (the "Discard" option on a rejected change).
    Task DiscardAsync(int transactionId);

    /// <summary>
    /// What the list should show. Pass the API's list to save it as the new offline cache, or
    /// null when offline to use the cache. Either way, queued changes are applied on top.
    /// </summary>
    Task<IReadOnlyList<LocalTransaction>> GetLocalTransactionsAsync(IReadOnlyList<TransactionDto>? fromServer);

    // Sends queued changes in order. Stops safely on 401, 5xx, or no connection.
    Task<SyncResult> SyncAsync(CancellationToken cancellationToken = default);

    // The real id for an offline-created transaction once it has synced, otherwise the id unchanged.
    int ResolveId(int transactionId);
}
