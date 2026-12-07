using FiscApp.Models;
using FiscApp.Models.Api;
using SQLite;

namespace FiscApp.Services.Offline;

// Types for offline save and sync (Feature 2). No MAUI types in this file, so FiscApp.Tests
// can compile it on its own.

/// <summary>What a queued change asks the API to do.</summary>
public enum ChangeKind
{
    Create,          // POST api/transactions
    Update,          // PUT api/transactions/{id}
    Delete,          // DELETE api/transactions/{id}
    UploadReceipt,   // POST api/transactions/{id}/receipt
    DeleteReceipt    // DELETE api/transactions/{id}/receipt
}

public enum ChangeStatus
{
    Pending,          // will be sent on the next sync
    NeedsAttention    // the API rejected it; skipped until the user edits or discards it
}

/// <summary>
/// One row of the sync queue (SQLite table "PendingChanges"), sent to the API in Id order.
/// A transaction created offline has a NEGATIVE TransactionId until its Create is synced;
/// SyncService then swaps in the real id on every later row.
/// </summary>
[Table("PendingChanges")]
public class PendingChange
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public ChangeKind Kind { get; set; }

    [Indexed]
    public int TransactionId { get; set; }

    // Create/Update: the TransactionWriteDto as JSON.
    public string? PayloadJson { get; set; }

    // UploadReceipt: the photo file on the phone.
    public string? ReceiptPath { get; set; }

    public ChangeStatus Status { get; set; }

    // NeedsAttention: the API's message, shown to the user.
    public string? Error { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// The last transaction list the API returned (SQLite table "CachedTransactions"), so the list
/// still shows when offline. Stored as the API's JSON, so the cache always matches TransactionDto.
/// </summary>
[Table("CachedTransactions")]
public class CachedTransaction
{
    [PrimaryKey]
    public int Id { get; set; }

    public string Json { get; set; } = string.Empty;
}

/// <summary>A transaction as the phone should show it: the API's data plus any unsynced changes.</summary>
public record LocalTransaction(
    TransactionDto Transaction,
    SyncState State = SyncState.Synced,
    string? Error = null,
    string? LocalReceiptPath = null);

/// <summary>What happened during one sync run.</summary>
public class SyncResult
{
    public int Synced { get; set; }
    public int NeedsAttention { get; set; }

    // Changes dropped because the transaction was deleted on the server (404).
    public int RemovedOnServer { get; set; }

    // Changes still in the queue afterwards (including NeedsAttention ones).
    public int Remaining { get; set; }

    // Sync stopped early. Nothing is lost: the rest stays queued for next time.
    public bool NeedsLogin { get; set; }      // 401: no token or it expired
    public bool WentOffline { get; set; }     // the API couldn't be reached
    public bool ServerError { get; set; }     // 5xx: try again later

    public bool StoppedEarly => NeedsLogin || WentOffline || ServerError;

    // Offline ids that now have a real id from the API (temporary id -> real id).
    public Dictionary<int, int> NewIds { get; } = new();

    /// <summary>One or two lines for the user, e.g. "2 changes synced. 1 needs attention."</summary>
    public string Summary
    {
        get
        {
            List<string> parts = new List<string>();

            if (Synced > 0)
            {
                parts.Add($"{Synced} {Plural(Synced)} synced.");
            }

            if (NeedsAttention > 0)
            {
                string verb = NeedsAttention == 1
                    ? "needs"
                    : "need";
                parts.Add($"{NeedsAttention} {Plural(NeedsAttention)} {verb} attention: long-press it to edit or discard.");
            }

            if (RemovedOnServer > 0)
            {
                parts.Add($"{RemovedOnServer} {Plural(RemovedOnServer)} skipped because the transaction was deleted on the server.");
            }

            if (WentOffline)
            {
                parts.Add("Stopped: the API can't be reached. The rest will sync later.");
            }

            if (ServerError)
            {
                parts.Add("Stopped: the API had a problem. The rest will sync later.");
            }

            if (NeedsLogin)
            {
                parts.Add("Log in to sync the rest.");
            }

            string summary = parts.Count == 0
                ? "Nothing to sync."
                : string.Join("\n", parts);

            return summary;
        }
    }

    private static string Plural(int count)
    {
        string word = count == 1
            ? "change"
            : "changes";

        return word;
    }
}
