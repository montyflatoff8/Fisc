namespace FiscApp.Models;

/// <summary>Where a transaction stands with the API (see Services/Offline/SyncService.cs).</summary>
public enum SyncState
{
    Synced,           // matches the API
    Pending,          // saved on the phone, waiting to be sent
    NeedsAttention    // the API rejected it (400/409): the user must edit or discard it
}
