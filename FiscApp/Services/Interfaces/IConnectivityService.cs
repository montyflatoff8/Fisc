namespace FiscApp.Services.Interfaces;

/// <summary>
/// Whether the phone has a network connection. Wraps MAUI's Connectivity so ViewModels can be
/// tested. Note: "online" only means there's a network - the API itself may still be down,
/// so API calls still handle "can't reach the API" separately.
/// </summary>
public interface IConnectivityService
{
    bool IsOnline { get; }

    // Raised when the connection is lost or comes back. Argument = IsOnline.
    event EventHandler<bool>? ConnectivityChanged;
}
