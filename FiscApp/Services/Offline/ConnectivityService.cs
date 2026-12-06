using FiscApp.Services.Interfaces;

namespace FiscApp.Services.Offline;

/// <summary>
/// MAUI implementation of IConnectivityService. Needs the ACCESS_NETWORK_STATE permission on
/// Android (already in AndroidManifest.xml). Singleton: one subscription for the whole app.
/// </summary>
public class ConnectivityService : IConnectivityService
{
    private bool _wasOnline;

    public ConnectivityService()
    {
        _wasOnline = IsOnline;
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
    }

    public bool IsOnline => Connectivity.Current.NetworkAccess == NetworkAccess.Internet;

    public event EventHandler<bool>? ConnectivityChanged;

    // Android can report several changes in a row (e.g. Wi-Fi to mobile data); only pass on
    // real online/offline switches.
    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        var isOnline = IsOnline;
        if (isOnline == _wasOnline)
        {
            return;
        }

        _wasOnline = isOnline;

        // The event can arrive on a background thread; the ViewModel updates bound properties.
        MainThread.BeginInvokeOnMainThread(() => ConnectivityChanged?.Invoke(this, isOnline));
    }
}
