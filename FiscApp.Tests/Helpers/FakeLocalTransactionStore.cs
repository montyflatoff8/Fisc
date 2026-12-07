using FiscApp.Models.Api;
using FiscApp.Services.Interfaces;
using FiscApp.Services.Offline;

namespace FiscApp.Tests.Helpers;

/// <summary>
/// In-memory ILocalTransactionStore. Like SQLite, every read returns NEW objects, so a test
/// fails if SyncService ever relies on an old copy of a queue row.
/// </summary>
public class FakeLocalTransactionStore : ILocalTransactionStore
{
    private readonly List<PendingChange> _changes = new();
    private List<TransactionDto> _cache = new();
    private int _nextId = 1;

    public IReadOnlyList<PendingChange> Changes => _changes.Select(Copy).ToList();

    public Task<IReadOnlyList<TransactionDto>> GetCachedTransactionsAsync() =>
        Task.FromResult<IReadOnlyList<TransactionDto>>(_cache.ToList());

    public Task ReplaceCachedTransactionsAsync(IEnumerable<TransactionDto> transactions)
    {
        _cache = transactions.ToList();
        return Task.CompletedTask;
    }

    public Task<List<PendingChange>> GetPendingChangesAsync() =>
        Task.FromResult(_changes.OrderBy(c => c.Id).Select(Copy).ToList());

    public Task AddPendingChangeAsync(PendingChange change)
    {
        change.Id = _nextId++;
        _changes.Add(Copy(change));
        return Task.CompletedTask;
    }

    public Task UpdatePendingChangeAsync(PendingChange change)
    {
        var index = _changes.FindIndex(c => c.Id == change.Id);
        if (index >= 0) _changes[index] = Copy(change);
        return Task.CompletedTask;
    }

    public Task RemovePendingChangeAsync(PendingChange change)
    {
        _changes.RemoveAll(c => c.Id == change.Id);
        return Task.CompletedTask;
    }

    private static PendingChange Copy(PendingChange c) => new()
    {
        Id = c.Id,
        Kind = c.Kind,
        TransactionId = c.TransactionId,
        PayloadJson = c.PayloadJson,
        ReceiptPath = c.ReceiptPath,
        Status = c.Status,
        Error = c.Error,
        CreatedAtUtc = c.CreatedAtUtc
    };
}
