using CommunityToolkit.Mvvm.ComponentModel;
using FiscApp.Services.Interfaces;

namespace FiscApp.ViewModels;

/// <summary>
/// Shared base for every ViewModel in the app. Inherits from CommunityToolkit.Mvvm's
/// ObservableObject, which already implements INotifyPropertyChanged and provides the
/// [ObservableProperty] source generator used throughout the ViewModels below (it turns a
/// private field into a full bindable property with change notification, without writing out
/// a backing-field/getter/setter/OnPropertyChanged block by hand for every single property).
///
/// A ViewModel should never directly call Page.DisplayAlert — that would tie application logic
/// back to a specific UI control, exactly what MVVM is meant to avoid. Instead, a ViewModel
/// raises AlertRequested and the Page (which does know how to show a native alert) subscribes
/// to it in its constructor. This keeps validation/error messages in the ViewModel while the
/// actual alert dialog stays a "view concern".
/// </summary>
public abstract class BaseViewModel : ObservableObject
{
    public event Func<string, string, string, Task>? AlertRequested;

    protected Task ShowAlertAsync(string title, string message, string cancel = "OK")
    {
        // No page listening (e.g. in a test) = nothing to show.
        Task shown = AlertRequested?.Invoke(title, message, cancel) ?? Task.CompletedTask;

        return shown;
    }

    // Same idea as AlertRequested, but for Page.DisplayActionSheet — used by the long-press
    // gesture's "View Details / Edit / Delete" menu. The Page subscribes this to its own DisplayActionSheet call.
    public event Func<string, string, string?, string[], Task<string>>? ActionSheetRequested;

    protected Task<string> ShowActionSheetAsync(string title, string cancel, string? destruction, string[] buttons)
    {
        // No page listening = treat it as "cancel".
        Task<string> choice = ActionSheetRequested?.Invoke(title, cancel, destruction, buttons) ?? Task.FromResult(cancel);

        return choice;
    }

    // Yes/No question (Page.DisplayAlertAsync with two buttons). Returns true for the accept button.
    // Arguments: title, message, accept, cancel.
    public event Func<string, string, string, string, Task<bool>>? ConfirmRequested;

    protected Task<bool> ShowConfirmAsync(string title, string message, string accept, string cancel)
    {
        // No page listening (e.g. in a test) = treat it as "cancel".
        Task<bool> answer = ConfirmRequested?.Invoke(title, message, accept, cancel) ?? Task.FromResult(false);

        return answer;
    }

    // Same idea again, for Page.DisplayPromptAsync (a dialog with a text box). Used by the
    // Budget page's "Edit Limit" swipe action. Returns null if the user cancels.
    // Arguments: title, message, initial value.
    public event Func<string, string, string, Task<string?>>? PromptRequested;

    protected Task<string?> ShowPromptAsync(string title, string message, string initialValue)
    {
        // No page listening = treat it as "cancel".
        Task<string?> input = PromptRequested?.Invoke(title, message, initialValue) ?? Task.FromResult<string?>(null);

        return input;
    }

    // Shown whenever the API can't be reached at all (stopped, still starting Docker, wrong address).
    protected const string ApiUnreachableMessage = "Can't reach the API. Is it running?";

    /// <summary>
    /// Shared reaction to a 401 from any WRITE call: the token is missing or expired, so forget
    /// it and open the Login page with an explanation. (Not used by the Login page itself -
    /// there, a 401 means "wrong username or password".)
    /// </summary>
    protected static async Task SendToLoginAsync(IAuthService auth, string message = "Please log in to make changes.")
    {
        await auth.LogoutAsync();
        // Query parameter -> LoginViewModel.ApplyQueryAttributes. Escaped because it contains spaces.
        await Shell.Current.GoToAsync($"{Routes.Login}?message={Uri.EscapeDataString(message)}");
    }
}
