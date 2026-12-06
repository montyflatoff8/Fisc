using FiscApp.Models.Api;
using FiscApp.Services.Offline;

namespace FiscApp.Services.Interfaces;

/// <summary>
/// The phone's own database (SQLite): the last list loaded from the API, and the queue of
/// changes waiting to be synced. Only storage - the sync rules live in SyncService.
/// </summary>
public interface ILocalTransactionStore
{
    Task<IReadOnlyList<TransactionDto>> GetCachedTransactionsAsync();

    // Replaces the whole cache with a fresh list from the API.
    Task ReplaceCachedTransactionsAsync(IEnumerable<TransactionDto> transactions);

    // Oldest first: the order they must be sent in.
    Task<List<PendingChange>> GetPendingChangesAsync();

    Task AddPendingChangeAsync(PendingChange change);

    Task UpdatePendingChangeAsync(PendingChange change);

    Task RemovePendingChangeAsync(PendingChange change);
}
