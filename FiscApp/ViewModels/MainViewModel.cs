using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FiscApp.Events;
using FiscApp.Models;
using FiscApp.Models.Api;
using FiscApp.Services;
using FiscApp.Services.Api;
using FiscApp.Services.Interfaces;
using FiscApp.Services.Offline;
using Microsoft.Extensions.Logging;

namespace FiscApp.ViewModels;

/// <summary>
/// Backs MainPage (the Transaction List page). Owns every form field the "add/edit transaction"
/// UI needs as a bindable property, and every action as a Command — MainPage.xaml.cs itself now
/// contains nothing but InitializeComponent() and wiring the alert/action-sheet/confirm events up
/// to the real dialog calls, since a ViewModel shouldn't call those directly.
///
/// Final project features:
///   Feature 1 - receipt photos: Take/Choose/Remove/View receipt (IReceiptPhotoService, ReceiptPage).
///   Feature 2 - offline save and sync: when the API can't be reached, saves and deletes go into
///               ISyncService's queue and are sent later (automatically, or with "Sync now").
/// Logs transaction ids, counts and status codes only - never descriptions, amounts or notes.
/// </summary>
public partial class MainViewModel : BaseViewModel
{
    private readonly IFinanceDataStore store;
    private readonly IAuthService auth;
    private readonly ITransactionApiClient api;
    private readonly ISyncService sync;
    private readonly IConnectivityService connectivity;
    private readonly IReceiptPhotoService photos;
    private readonly ILogger<MainViewModel> logger;

    // Text of the toolbar button. Refreshed every time the page appears, because logging in
    // happens on another page and we come back here afterwards.
    [ObservableProperty]
    private string loginButtonText = "Log in";

    // Who is signed in, shown next to the Log out button so users can check it's the right
    // account. Empty when logged out (the label is hidden). Refreshed with LoginButtonText.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignedInUser))]
    [NotifyPropertyChangedFor(nameof(SignedInText))]
    private string signedInUsername = string.Empty;

    public bool HasSignedInUser => !string.IsNullOrEmpty(SignedInUsername);
    public string SignedInText => $"Signed in as {SignedInUsername}";

    // Problem loading the list (e.g. a 500 from the API). Empty = hidden.
    [ObservableProperty]
    private string statusMessage = string.Empty;

    // Bound to the RefreshView's spinner (pull down on the list to reload).
    [ObservableProperty]
    private bool isRefreshing;

    // ---------- Offline banner + Sync now (Feature 2) ----------

    // True when the last API call couldn't reach the API (no network, or the API is stopped).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSyncBanner))]
    [NotifyPropertyChangedFor(nameof(SyncBannerText))]
    private bool isOffline;

    // Changes saved on the phone, waiting to be sent.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSyncBanner))]
    [NotifyPropertyChangedFor(nameof(SyncBannerText))]
    [NotifyCanExecuteChangedFor(nameof(SyncNowCommand))]
    private int pendingCount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncNowCommand))]
    private bool isSyncing;

    public bool ShowSyncBanner => IsOffline || PendingCount > 0;

    public string SyncBannerText => (IsOffline, PendingCount) switch
    {
        (true, 0) => "You're offline. Changes you make are saved on this phone.",
        (true, int n) => $"You're offline. {n} {Changes(n)} will sync when you're back online.",
        (false, int n) => $"{n} {Changes(n)} waiting to sync."
    };

    private static string Changes(int n)
    {
        string word = n == 1
            ? "change"
            : "changes";

        return word;
    }

    // ---------- Form validation messages ----------

    // Validation messages from the API (400), shown under the matching form field.
    // Empty = hidden (MainPage uses an IsStringNotNullOrEmpty converter for IsVisible).
    [ObservableProperty]
    private string descriptionError = string.Empty;

    [ObservableProperty]
    private string amountError = string.Empty;

    [ObservableProperty]
    private string notesError = string.Empty;

    // Errors that don't belong to one of the fields above (date, type, category).
    [ObservableProperty]
    private string formError = string.Empty;

    // ---------- Form fields ----------

    // [ObservableProperty] (from CommunityToolkit.Mvvm) generates a public "Description" property
    // with change notification from this private field — equivalent to writing out a full
    // get/set/OnPropertyChanged block by hand, just without the boilerplate.
    [ObservableProperty]
    private string description = string.Empty;

    [ObservableProperty]
    private string amountText = string.Empty;

    [ObservableProperty]
    private string? notes;

    [ObservableProperty]
    private DateTime date = DateTime.Today;

    [ObservableProperty]
    private TransactionType? selectedType;

    [ObservableProperty]
    private BudgetCategory? selectedCategory;

    // Runs automatically when SelectedType changes (generated partial method). Category only
    // applies to expenses, so switching to Income clears any selected category. The category
    // picker itself is always visible in MainPage.xaml; IsExpenseSelected is available for
    // binding but isn't currently used there.
    partial void OnSelectedTypeChanged(TransactionType? value)
    {
        OnPropertyChanged(nameof(IsExpenseSelected));
        if (value != TransactionType.Expense)
        {
            SelectedCategory = null;
        }
    }

    public bool IsExpenseSelected => SelectedType == TransactionType.Expense;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    [NotifyPropertyChangedFor(nameof(HasFormReceipt))]
    [NotifyPropertyChangedFor(nameof(ReceiptStatusText))]
    [NotifyPropertyChangedFor(nameof(ReceiptPreview))]
    [NotifyPropertyChangedFor(nameof(HasReceiptPreview))]
    private Transaction? editingTransaction;

    // Non-null EditingTransaction = the form is in "edit" mode rather than "add" mode.
    public bool IsEditing => EditingTransaction is not null;

    public string SaveButtonText => IsEditing
        ? "Save Changes"
        : "Add Transaction";

    // ---------- Receipt in the form (Feature 1) ----------

    // A photo just taken or chosen, not saved yet. Uploaded (or queued) when the user taps Save.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormReceipt))]
    [NotifyPropertyChangedFor(nameof(ReceiptStatusText))]
    [NotifyPropertyChangedFor(nameof(ReceiptPreview))]
    [NotifyPropertyChangedFor(nameof(HasReceiptPreview))]
    private string? newReceiptPath;

    // Editing a transaction that has a receipt, and the user tapped "Remove".
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormReceipt))]
    [NotifyPropertyChangedFor(nameof(ReceiptStatusText))]
    [NotifyPropertyChangedFor(nameof(ReceiptPreview))]
    [NotifyPropertyChangedFor(nameof(HasReceiptPreview))]
    private bool removeReceipt;

    // The form currently has a receipt: a new photo, or the existing one being kept.
    public bool HasFormReceipt =>
        NewReceiptPath is not null || (!RemoveReceipt && EditingTransaction?.ShowReceiptIcon == true);

    public string ReceiptStatusText
    {
        get
        {
            string text;

            if (NewReceiptPath is not null)
            {
                text = "New receipt photo - saved when you tap Save.";
            }
            else if (HasFormReceipt)
            {
                text = "Receipt attached.";
            }
            else if (RemoveReceipt)
            {
                text = "Receipt will be removed when you tap Save.";
            }
            else
            {
                text = "No receipt.";
            }

            return text;
        }
    }

    // Thumbnail of a photo that's on the phone. (An uploaded receipt opens with "View" instead.)
    public ImageSource? ReceiptPreview
    {
        get
        {
            ImageSource? preview = null;

            if (NewReceiptPath is not null)
            {
                preview = ImageSource.FromFile(NewReceiptPath);
            }
            else if (!RemoveReceipt && EditingTransaction?.LocalReceiptPath is { } local)
            {
                preview = ImageSource.FromFile(local);
            }

            return preview;
        }
    }

    public bool HasReceiptPreview => ReceiptPreview is not null;

    // Hides "Take photo" on devices without a camera; "Choose photo" still works.
    public bool CanTakePhoto => photos.IsCaptureSupported;

    // Pass-throughs to the shared store so the page binds to the same live collections
    // the Budget and Reports ViewModels watch.
    public ObservableCollection<Transaction> Transactions => store.Transactions;
    public ObservableCollection<FinancialGoal> Goals => store.Goals;
    public ObservableCollection<BudgetCategory> Categories => store.Categories;
    public TransactionType[] TransactionTypes { get; } = Enum.GetValues<TransactionType>();

    public MainViewModel(IFinanceDataStore store, IAuthService auth, ITransactionApiClient api,
        ISyncService sync, IConnectivityService connectivity, IReceiptPhotoService photos,
        ILogger<MainViewModel> logger)
    {
        this.store = store;
        this.auth = auth;
        this.api = api;
        this.sync = sync;
        this.connectivity = connectivity;
        this.photos = photos;
        this.logger = logger;

        // CUSTOM EVENT SUBSCRIPTIONS (see Events/TransactionEvents.cs).
        // The gestures on MainPage never change data directly — they only RAISE these events on
        // the shared store. These two subscriptions are where the ViewModel actually reacts:
        //   TransactionDeletedEvent       → remove the transaction from the model
        //   TransactionEditRequestedEvent → open the edit form for that transaction
        store.TransactionDeleted += OnTransactionDeleted;
        store.TransactionEditRequested += OnTransactionEditRequested;

        // Offer to sync when the connection comes back (Feature 2).
        connectivity.ConnectivityChanged += OnConnectivityChanged;
    }

    // Called by MainPage.OnAppearing: first launch, and every time we return (e.g. from Login).
    public async Task OnAppearingAsync()
    {
        await RefreshSignedInStateAsync();
        await LoadTransactionsAsync();
    }

    // Pull-to-refresh on the list.
    [RelayCommand]
    private async Task Refresh()
    {
        await LoadTransactionsAsync();
        IsRefreshing = false;
    }

    // ---------- Loading the list ----------

    /// <summary>
    /// Online: send any offline changes first (syncFirst), then GET api/transactions (public -
    /// works logged out) and save that list as the offline cache.
    /// Offline: show the cached list. Either way, unsynced changes are shown on top of it.
    /// </summary>
    private async Task LoadTransactionsAsync(bool syncFirst = true)
    {
        IReadOnlyList<TransactionDto>? fromServer = null;

        if (connectivity.IsOnline)
        {
            try
            {
                if (syncFirst && await sync.GetPendingCountAsync() > 0)
                {
                    await RunSyncAsync(showSummary: false);
                }

                ApiResult<IReadOnlyList<TransactionDto>> result = await api.GetAllAsync();
                if (result.IsSuccess)
                {
                    fromServer = result.Value;
                    IsOffline = false;
                    StatusMessage = string.Empty;
                    logger.LogDebug("Loaded {Count} transactions from the API", fromServer?.Count ?? 0);
                }
                else
                {
                    // e.g. 500: show the message, and the cached list below.
                    logger.LogWarning("Loading transactions failed with status {StatusCode}; showing the offline cache",
                        result.StatusCode);
                    StatusMessage = result.ErrorMessage;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // API stopped or still starting. The banner says so; pull down to retry.
                logger.LogWarning(ex, "API unreachable while loading transactions; showing the offline cache");
                IsOffline = true;
            }
        }
        else
        {
            logger.LogDebug("No connection; showing the offline cache");
            IsOffline = true;
        }

        await ShowTransactionsAsync(fromServer);
    }

    // Puts the server list (or the offline cache) plus queued changes into the shared store.
    private async Task ShowTransactionsAsync(IReadOnlyList<TransactionDto>? fromServer)
    {
        IReadOnlyList<LocalTransaction> local = await sync.GetLocalTransactionsAsync(fromServer);

        // ResolveCategory turns "Groceries" into the local BudgetCategory object, so the Budget
        // and Reports pages keep working.
        store.ReplaceTransactions(local.Select(ToModel));
        PendingCount = await sync.GetPendingCountAsync();
    }

    private Transaction ToModel(LocalTransaction local)
    {
        Transaction transaction = local.Transaction.ToModel(store.ResolveCategory);
        transaction.SyncState = local.State;
        transaction.SyncError = local.Error;
        transaction.LocalReceiptPath = local.LocalReceiptPath;

        return transaction;
    }

    // Toolbar button: logged out -> open the Login page; logged in -> forget the token.
    [RelayCommand]
    private async Task LoginLogout()
    {
        if (await auth.IsLoggedInAsync())
        {
            await auth.LogoutAsync();
            await RefreshSignedInStateAsync();
        }
        else
        {
            await Shell.Current.GoToAsync(Routes.Login);
        }
    }

    // Toolbar text and the "Signed in as ..." label both come from the stored token.
    private async Task RefreshSignedInStateAsync()
    {
        bool loggedIn = await auth.IsLoggedInAsync();
        string? username = loggedIn
            ? await auth.GetSignedInUsernameAsync()
            : null;

        LoginButtonText = loggedIn
            ? "Log out"
            : "Log in";
        SignedInUsername = username ?? string.Empty;
    }

    // ---------- Sync (Feature 2) ----------

    private bool CanSyncNow()
    {
        bool canSync = !IsSyncing && PendingCount > 0;

        return canSync;
    }

    // The banner's "Sync now" button.
    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    private async Task SyncNow()
    {
        bool finished = await RunSyncAsync(showSummary: true);
        if (finished)
        {
            await LoadTransactionsAsync(syncFirst: false);
        }
    }

    /// <summary>
    /// Sends the queue. Returns false if the user was sent to the Login page (the sync carries
    /// on automatically when they come back, because OnAppearing loads with syncFirst).
    /// Problems (rejected changes, deleted on the server) are always reported; a clean
    /// background sync is silent.
    /// </summary>
    private async Task<bool> RunSyncAsync(bool showSummary)
    {
        bool finished = true;

        if (IsSyncing)
        {
            logger.LogDebug("Sync already running; not starting another");
        }
        else
        {
            IsSyncing = true;
            try
            {
                SyncResult result = await sync.SyncAsync();
                IsOffline = result.WentOffline;

                if (result.NeedsLogin && showSummary)
                {
                    logger.LogInformation("Sync needs a login; opening the Login page");
                    await SendToLoginAsync(auth, "Log in to sync the changes saved on this phone.");
                    finished = false;
                }
                else if (showSummary || result.NeedsAttention > 0 || result.RemovedOnServer > 0)
                {
                    await ShowAlertAsync("Sync", result.Summary);
                }
            }
            finally
            {
                IsSyncing = false;
                PendingCount = await sync.GetPendingCountAsync();
            }
        }

        return finished;
    }

    // ConnectivityService raises this only when the phone goes offline or comes back online.
    // Entry guard for "offer to sync when back online": an async void handler must never throw.
    private async void OnConnectivityChanged(object? sender, bool isOnline)
    {
        try
        {
            if (!isOnline)
            {
                IsOffline = true;
            }
            else
            {
                await OfferSyncAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Handling the connection change failed");
        }
    }

    private async Task OfferSyncAsync()
    {
        int pending = await sync.GetPendingCountAsync();

        if (pending == 0)
        {
            await LoadTransactionsAsync(syncFirst: false);
        }
        else
        {
            logger.LogInformation("Back online with {PendingCount} queued changes; asking to sync", pending);
            bool syncNow = await ShowConfirmAsync("Back Online",
                $"You have {pending} {Changes(pending)} saved on this phone. Sync now?", "Sync now", "Later");
            if (syncNow)
            {
                await SyncNow();
            }
            else
            {
                await LoadTransactionsAsync(syncFirst: false);
            }
        }
    }

    // True when a change to this transaction must go through the sync queue instead of straight
    // to the API: no network, it only exists on the phone, or it already has queued changes
    // (they must be sent first, in order).
    private bool MustQueue(Transaction? transaction)
    {
        bool mustQueue = !connectivity.IsOnline ||
            transaction is not null && (sync.ResolveId(transaction.Id) < 0 || transaction.SyncState != SyncState.Synced);

        return mustQueue;
    }

    // ---------- Delete ----------

    // Handler for TransactionDeletedEvent: this is the ViewModel "being informed" that the user
    // swiped to delete. Online, it asks the API to delete first, and only removes the row locally
    // once the API agrees. Offline, the delete is queued. ("async void" is only acceptable here
    // because it's an event handler.)
    private async void OnTransactionDeleted(object? sender, TransactionDeletedEvent e)
    {
        int transactionId = e.Transaction.Id;
        bool queueDelete = MustQueue(e.Transaction);

        if (!queueDelete)
        {
            try
            {
                ApiResult result = await api.DeleteAsync(transactionId);

                if (result.IsUnauthorized)
                {
                    // Not logged in (or token expired): nothing was deleted. Go log in, then try again.
                    logger.LogInformation("Delete of transaction {TransactionId} needs a login", transactionId);
                    await SendToLoginAsync(auth);
                }
                else if (!result.IsSuccess && !result.IsNotFound)
                {
                    logger.LogWarning("Delete of transaction {TransactionId} failed with status {StatusCode}",
                        transactionId, result.StatusCode);
                    await ShowAlertAsync("Couldn't Delete", result.ErrorMessage);
                }
                else
                {
                    // 204 = deleted. 404 = already gone (e.g. deleted in Postman). Either way, remove it here.
                    logger.LogInformation("Deleted transaction {TransactionId}", transactionId);
                    RemoveFromList(e.Transaction);
                    // Reload so the offline cache matches the API again.
                    await LoadTransactionsAsync(syncFirst: false);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // Can't reach the API: queue the delete instead.
                logger.LogWarning(ex, "API unreachable; queueing the delete of transaction {TransactionId}", transactionId);
                IsOffline = true;
                queueDelete = true;
            }
        }

        if (queueDelete)
        {
            await sync.QueueDeleteAsync(transactionId);
            RemoveFromList(e.Transaction);
            PendingCount = await sync.GetPendingCountAsync();
        }
    }

    private void RemoveFromList(Transaction transaction)
    {
        store.RemoveTransaction(transaction);

        // If the deleted transaction was open in the edit form, clear the form so the user
        // can't "save changes" to something that no longer exists.
        if (EditingTransaction == transaction)
        {
            ResetForm();
        }
    }

    // Handler for TransactionEditRequestedEvent: loads the transaction into the form.
    private void OnTransactionEditRequested(object? sender, TransactionEditRequestedEvent e)
        => PopulateFormForEdit(e.Transaction);

    // ---------- Save ----------

    // Bound to the Add/Save button. Checks the form locally first (instant feedback), then sends
    // it to the API: POST for a new transaction, PUT when editing. If the API can't be reached,
    // it's saved on the phone and synced later instead. AsyncRelayCommand disables the button
    // while this runs (no double-saves).
    [RelayCommand]
    private async Task SaveTransaction()
    {
        ClearFieldErrors();
        decimal amount = 0;

        if (string.IsNullOrWhiteSpace(Description))
        {
            await ShowAlertAsync("Missing Description", "Please describe what this transaction was for.");
        }
        else if (!decimal.TryParse(AmountText, out amount) || amount <= 0)
        {
            await ShowAlertAsync("Invalid Amount", "Please enter an amount greater than zero.");
        }
        // Requirement: an unselected type must NOT silently become an Expense — it has to be
        // an explicit choice.
        else if (SelectedType is null)
        {
            await ShowAlertAsync("Missing Type", "Please choose whether this is an Income or an Expense.");
        }
        // Requirement: an expense can't be saved without a category.
        else if (SelectedType == TransactionType.Expense && SelectedCategory is null)
        {
            await ShowAlertAsync("Missing Category", "Please choose a budget category for this expense.");
        }
        else
        {
            Transaction transaction = BuildTransaction(amount, SelectedType.Value);
            await SubmitAsync(transaction);
        }
    }

    // The form's values as a Transaction (call only once the form has been checked).
    private Transaction BuildTransaction(decimal amount, TransactionType type)
    {
        string? trimmedNotes = string.IsNullOrWhiteSpace(Notes)
            ? null
            : Notes.Trim();
        BudgetCategory? category = type == TransactionType.Expense
            ? SelectedCategory
            : null;

        Transaction transaction = new Transaction
        {
            Id = EditingTransaction?.Id ?? 0,
            Description = Description.Trim(),
            Amount = amount,
            Type = type,
            Date = Date,
            Notes = trimmedNotes,
            Category = category
        };

        return transaction;
    }

    // Online: POST/PUT, then the receipt. If the API can't be reached (or the change must wait
    // behind queued ones), saved on the phone instead.
    private async Task SubmitAsync(Transaction transaction)
    {
        bool saveOffline = MustQueue(EditingTransaction);

        if (!saveOffline)
        {
            int? savedId = null;
            try
            {
                savedId = await SaveOnlineAsync(transaction);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // Can't reach the API: nothing was saved there, so save on the phone instead.
                logger.LogWarning(ex, "API unreachable; saving the transaction on the phone");
                IsOffline = true;
                saveOffline = true;
            }

            if (savedId is not null)
            {
                logger.LogInformation("Saved transaction {TransactionId}", savedId.Value);
                await SaveReceiptChangesOnlineAsync(savedId.Value);
                ResetForm();
                // Reload so the offline cache matches the API again.
                await LoadTransactionsAsync(syncFirst: false);
            }
        }

        if (saveOffline)
        {
            await SaveOfflineAsync(transaction);
        }
    }

    // POST or PUT. Returns the saved transaction's id, or null if the API refused (and the
    // user has been told why). Throws if the API can't be reached.
    private async Task<int?> SaveOnlineAsync(Transaction transaction)
    {
        int? savedId = null;

        if (EditingTransaction is not null)
        {
            // PUT api/transactions/{id} -> 204 No Content.
            int editingId = EditingTransaction.Id;
            ApiResult updated = await api.UpdateAsync(editingId, transaction.ToWriteDto());
            if (updated.IsSuccess)
            {
                savedId = editingId;
            }
            else
            {
                await HandleSaveFailureAsync(updated);
            }
        }
        else
        {
            // POST api/transactions -> 201 with the saved transaction (now with its real Id).
            ApiResult<TransactionDto> created = await api.CreateAsync(transaction.ToWriteDto());
            if (created.IsSuccess)
            {
                savedId = created.Value!.Id;
            }
            else
            {
                await HandleSaveFailureAsync(created);
            }
        }

        return savedId;
    }

    /// <summary>
    /// After a successful POST/PUT: upload the new receipt photo, or remove the old one.
    /// If that part can't reach the API, it's queued, so the photo isn't lost.
    /// </summary>
    private async Task SaveReceiptChangesOnlineAsync(int transactionId)
    {
        if (NewReceiptPath is { } path)
        {
            // From here the sync queue (or the upload) owns the file, so ResetForm won't delete it.
            NewReceiptPath = null;
            await UploadReceiptOnlineAsync(transactionId, path);
        }
        else if (RemoveReceipt)
        {
            await DeleteReceiptOnlineAsync(transactionId);
        }
    }

    private async Task UploadReceiptOnlineAsync(int transactionId, string path)
    {
        try
        {
            ApiResult uploaded;
            await using (FileStream image = File.OpenRead(path))
            {
                string contentType = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    ? "image/png"
                    : "image/jpeg";
                uploaded = await api.UploadReceiptAsync(transactionId, image, contentType);
            }

            if (uploaded.IsSuccess)
            {
                logger.LogInformation("Uploaded receipt for transaction {TransactionId}", transactionId);
                DeleteLocalPhoto(path);
            }
            else if (uploaded.IsValidationError || uploaded.IsNotFound)
            {
                // e.g. "The receipt must be 5 MB or smaller." The transaction itself was saved.
                logger.LogWarning("Receipt for transaction {TransactionId} rejected with status {StatusCode}",
                    transactionId, uploaded.StatusCode);
                DeleteLocalPhoto(path);
                await ShowAlertAsync("Receipt Not Saved", uploaded.ErrorMessage);
            }
            else
            {
                // 401 or 5xx: keep it and try again on the next sync.
                logger.LogWarning("Receipt upload for transaction {TransactionId} failed with status {StatusCode}; queued",
                    transactionId, uploaded.StatusCode);
                await sync.QueueReceiptUploadAsync(transactionId, path);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning(ex, "API unreachable; queueing the receipt for transaction {TransactionId}", transactionId);
            IsOffline = true;
            await sync.QueueReceiptUploadAsync(transactionId, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Couldn't read the receipt photo for transaction {TransactionId}", transactionId);
            await ShowAlertAsync("Receipt Not Saved", "The photo couldn't be read from the phone. Please add it again.");
        }
    }

    private async Task DeleteReceiptOnlineAsync(int transactionId)
    {
        try
        {
            ApiResult removed = await api.DeleteReceiptAsync(transactionId);
            if (!removed.IsSuccess && !removed.IsNotFound)
            {
                logger.LogWarning("Receipt delete for transaction {TransactionId} failed with status {StatusCode}; queued",
                    transactionId, removed.StatusCode);
                await sync.QueueReceiptDeleteAsync(transactionId);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning(ex, "API unreachable; queueing the receipt delete for transaction {TransactionId}", transactionId);
            IsOffline = true;
            await sync.QueueReceiptDeleteAsync(transactionId);
        }
    }

    /// <summary>
    /// Saves the form into the sync queue (Feature 2). The row appears in the list straight away,
    /// marked "Pending sync". If there's a connection (the transaction only needed queuing
    /// because it had earlier unsynced changes), it syncs right away.
    /// </summary>
    private async Task SaveOfflineAsync(Transaction transaction)
    {
        int id;
        if (EditingTransaction is null)
        {
            id = await sync.QueueCreateAsync(transaction.ToWriteDto());
        }
        else
        {
            id = sync.ResolveId(EditingTransaction.Id);
            await sync.QueueUpdateAsync(id, transaction.ToWriteDto());
        }

        if (NewReceiptPath is { } path)
        {
            NewReceiptPath = null;   // the queue owns the file now
            await sync.QueueReceiptUploadAsync(id, path);
        }
        else if (RemoveReceipt)
        {
            await sync.QueueReceiptDeleteAsync(id);
        }

        logger.LogInformation("Saved transaction {TransactionId} on the phone for the next sync", id);
        ResetForm();

        if (connectivity.IsOnline && !IsOffline)
        {
            await LoadTransactionsAsync(syncFirst: true);
        }
        else
        {
            await ShowTransactionsAsync(fromServer: null);
        }
    }

    /// <summary>
    /// One place that decides what each failed save means for the user. The form keeps its
    /// values in every case, so nothing they typed is lost.
    /// </summary>
    private async Task HandleSaveFailureAsync(ApiResult result)
    {
        logger.LogWarning("Save rejected by the API with status {StatusCode}", result.StatusCode);

        if (result.IsUnauthorized)
        {
            // Logged out or token expired. This page stays on the navigation stack underneath
            // Login, so after logging in the form is still filled in - just tap Save again.
            await SendToLoginAsync(auth);
        }
        else if (result.IsValidationError)
        {
            ShowFieldErrors(result.Problem?.Errors);
        }
        else if (result.IsConflict)
        {
            await ShowAlertAsync("Duplicate Transaction", result.ErrorMessage);
        }
        else if (result.IsNotFound)
        {
            // Edited something that was deleted elsewhere (e.g. in Postman): reload the real list.
            await ShowAlertAsync("Not Found", result.ErrorMessage);
            ResetForm();
            await LoadTransactionsAsync();
        }
        else
        {
            await ShowAlertAsync("Couldn't Save", result.ErrorMessage);
        }
    }

    /// <summary>
    /// 400 from the API: put each message under its field. The keys are the API's JSON names
    /// ("description", "amount", "notes") - matched ignoring case, just in case. Anything else
    /// (date, type, category, or a body-level error) goes in the general error area.
    /// </summary>
    private void ShowFieldErrors(Dictionary<string, string[]>? errors)
    {
        if (errors is null || errors.Count == 0)
        {
            FormError = "Some of the values aren't valid.";
        }
        else
        {
            List<string> other = new List<string>();
            foreach ((string key, string[] messages) in errors)
            {
                string text = string.Join("\n", messages);
                switch (key.ToLowerInvariant())
                {
                    case "description":
                        DescriptionError = text;
                        break;
                    case "amount":
                        AmountError = text;
                        break;
                    case "notes":
                        NotesError = text;
                        break;
                    default:
                        other.Add(text);
                        break;
                }
            }

            FormError = string.Join("\n", other);
        }
    }

    private void ClearFieldErrors()
    {
        DescriptionError = AmountError = NotesError = FormError = string.Empty;
    }

    // ---------- Receipt buttons (Feature 1) ----------

    [RelayCommand]
    private async Task TakeReceiptPhoto()
    {
        await RunReceiptActionAsync("take a receipt photo", async () =>
        {
            ReceiptPhotoResult result = await photos.TakePhotoAsync();
            await UseReceiptPhotoAsync(result);
        });
    }

    [RelayCommand]
    private async Task ChooseReceiptPhoto()
    {
        await RunReceiptActionAsync("choose a receipt photo", async () =>
        {
            ReceiptPhotoResult result = await photos.PickPhotoAsync();
            await UseReceiptPhotoAsync(result);
        });
    }

    // Entry guard for the receipt photo feature: an unexpected failure in a receipt button is
    // logged and reported, and never takes the transaction form down with it.
    private async Task RunReceiptActionAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to {ReceiptAction}", action);
            await ShowAlertAsync("Receipt Problem", "Something went wrong with the receipt. Please try again.");
        }
    }

    private async Task UseReceiptPhotoAsync(ReceiptPhotoResult result)
    {
        logger.LogDebug("Receipt photo result: {Status}", result.Status);

        switch (result.Status)
        {
            case ReceiptPhotoStatus.Success:
                DeleteUnsavedPhoto();   // replacing a photo taken a moment ago
                NewReceiptPath = result.FilePath;
                RemoveReceipt = false;
                break;

            case ReceiptPhotoStatus.Cancelled:
                break;   // back to the form with nothing changed

            case ReceiptPhotoStatus.PermissionDenied:
            {
                bool openSettings = await ShowConfirmAsync("Camera Permission Needed",
                    "FiscApp needs the camera to photograph receipts. You can turn it on in Settings, " +
                    "or choose a photo from the gallery instead.",
                    "Open Settings", "Not now");
                if (openSettings)
                {
                    photos.OpenAppSettings();
                }
                break;
            }

            case ReceiptPhotoStatus.NotSupported:
                await ShowAlertAsync("No Camera", "This device has no camera. Choose a photo from the gallery instead.");
                break;

            default:
                await ShowAlertAsync("Couldn't Use Photo", result.Error ?? "Something went wrong with that photo. Please try again.");
                break;
        }
    }

    // The form's "Remove" button: drops a new photo, or marks the saved receipt for removal.
    [RelayCommand]
    private void RemoveFormReceipt()
    {
        if (NewReceiptPath is not null)
        {
            DeleteUnsavedPhoto();
            NewReceiptPath = null;
        }

        if (EditingTransaction?.ShowReceiptIcon == true)
        {
            RemoveReceipt = true;
        }
    }

    // The form's "View" button.
    [RelayCommand]
    private async Task ViewFormReceipt()
    {
        await RunReceiptActionAsync("open the form's receipt", async () =>
        {
            if (NewReceiptPath is not null)
            {
                await OpenReceiptPageAsync(path: NewReceiptPath, id: null);
            }
            else if (EditingTransaction is not null)
            {
                await OpenTransactionReceiptAsync(EditingTransaction);
            }
        });
    }

    // The receipt icon on a row (and "View Receipt" in the long-press menu).
    [RelayCommand]
    private async Task ViewReceipt(Transaction transaction)
    {
        await RunReceiptActionAsync("open a transaction's receipt", async () =>
        {
            await OpenTransactionReceiptAsync(transaction);
        });
    }

    private async Task OpenTransactionReceiptAsync(Transaction transaction)
    {
        if (transaction.LocalReceiptPath is not null)
        {
            await OpenReceiptPageAsync(path: transaction.LocalReceiptPath, id: null);
        }
        else if (transaction.HasReceipt)
        {
            await OpenReceiptPageAsync(path: null, id: sync.ResolveId(transaction.Id));
        }
    }

    private static Task OpenReceiptPageAsync(string? path, int? id)
    {
        // Passed as a dictionary (not in the URL), so the file path needs no escaping.
        Dictionary<string, object> parameters = new Dictionary<string, object>();
        if (path is not null)
        {
            parameters["path"] = path;
        }

        if (id is not null)
        {
            parameters["id"] = id.Value;
        }

        Task navigation = Shell.Current.GoToAsync(Routes.Receipt, parameters);

        return navigation;
    }

    private void DeleteUnsavedPhoto()
    {
        if (NewReceiptPath is not null)
        {
            DeleteLocalPhoto(NewReceiptPath);
        }
    }

    // A leftover photo only wastes a little space, so a failed delete is logged, not shown.
    private void DeleteLocalPhoto(string path)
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
            logger.LogWarning(ex, "Couldn't delete a receipt photo from the phone");
        }
    }

    // ---------- Gestures ----------

    // Bound to the "Edit" swipe action — populates the form immediately, no confirmation needed
    // since swiping and tapping "Edit" is already an explicit choice.
    [RelayCommand]
    private void EditTransaction(Transaction transaction) => PopulateFormForEdit(transaction);

    // GESTURE: swipe left → "Delete". Bound to the Delete SwipeItem in MainPage.xaml.
    // Raises TransactionDeletedEvent instead of deleting directly; OnTransactionDeleted (above)
    // is what actually removes the transaction when the event arrives.
    [RelayCommand]
    private void DeleteTransaction(Transaction transaction) => store.RaiseTransactionDeleted(transaction);

    /// <summary>
    /// GESTURE: long press on a transaction row (MainPage.xaml's toolkit:TouchBehavior).
    /// Pops up a menu, so extra actions are available without cluttering each row with buttons:
    ///   • "View Details"   – shows every field of the transaction (the "detailed view").
    ///   • "View Receipt"   – only when it has a receipt photo.
    ///   • "Edit"           – raises TransactionEditRequestedEvent (the "quick edit option").
    ///   • "Discard Offline Changes" – only when it has unsynced changes (e.g. rejected by the API).
    ///   • "Delete"         – raises TransactionDeletedEvent (same path as swipe-to-delete).
    /// Edit and Delete go through the store's custom events rather than calling
    /// PopulateFormForEdit / RemoveTransaction directly, so the gesture is decoupled from what
    /// "edit" or "delete" actually does.
    /// </summary>
    [RelayCommand]
    private async Task LongPressTransaction(Transaction transaction)
    {
        const string viewDetails = "View Details";
        const string viewReceipt = "View Receipt";
        const string edit = "Edit";
        const string discard = "Discard Offline Changes";
        const string delete = "Delete";

        List<string> buttons = new List<string> { viewDetails };
        if (transaction.ShowReceiptIcon)
        {
            buttons.Add(viewReceipt);
        }

        buttons.Add(edit);
        if (transaction.HasSyncStatus)
        {
            buttons.Add(discard);
        }

        string choice = await ShowActionSheetAsync(
            $"{transaction.Description} ({transaction.DisplayAmount})",
            "Cancel",
            delete,
            buttons.ToArray());

        switch (choice)
        {
            case viewDetails:
                await ShowAlertAsync("Transaction Details", BuildDetailsText(transaction), "Close");
                break;
            case viewReceipt:
                await ViewReceipt(transaction);
                break;
            case edit:
                store.RaiseTransactionEditRequested(transaction);
                break;
            case discard:
                await DiscardOfflineChangesAsync(transaction);
                break;
            case delete:
                store.RaiseTransactionDeleted(transaction);
                break;
        }
    }

    private async Task DiscardOfflineChangesAsync(Transaction transaction)
    {
        bool confirmed = await ShowConfirmAsync("Discard Offline Changes",
            "Undo the changes to this transaction that haven't synced? This can't be undone.",
            "Discard", "Cancel");

        if (confirmed)
        {
            logger.LogInformation("Discarding offline changes for transaction {TransactionId}", transaction.Id);
            await sync.DiscardAsync(transaction.Id);
            if (EditingTransaction == transaction)
            {
                ResetForm();
            }

            await LoadTransactionsAsync(syncFirst: false);
        }
    }

    // Builds the multi-line body of the "View Details" pop-up.
    private static string BuildDetailsText(Transaction t)
    {
        string notesText = string.IsNullOrWhiteSpace(t.Notes)
            ? "(none)"
            : t.Notes;
        string receiptText = t.ShowReceiptIcon
            ? "Yes"
            : "No";

        string text =
            $"Description: {t.Description}\n" +
            $"Amount: {t.DisplayAmount}\n" +
            $"Type: {t.Type}\n" +
            $"Category: {t.CategoryDisplay}\n" +
            $"Date: {t.Date:dddd, MMMM d, yyyy}\n" +
            $"Notes: {notesText}\n" +
            $"Receipt: {receiptText}";

        if (t.HasSyncStatus)
        {
            text += $"\nSync: {t.SyncLabel}";
        }

        if (!string.IsNullOrWhiteSpace(t.SyncError))
        {
            text += $"\nProblem: {t.SyncError}";
        }

        return text;
    }

    // Copies a transaction's values into the form and switches it into edit mode.
    private void PopulateFormForEdit(Transaction transaction)
    {
        ClearFieldErrors();
        DeleteUnsavedPhoto();
        NewReceiptPath = null;
        RemoveReceipt = false;
        EditingTransaction = transaction;
        Description = transaction.Description;
        AmountText = transaction.Amount.ToString();
        Notes = transaction.Notes;
        Date = transaction.Date;
        SelectedType = transaction.Type;
        SelectedCategory = transaction.Category;
    }

    // Clears every field and leaves edit mode (button text goes back to "Add Transaction").
    // A photo that was taken but never saved is deleted from the phone.
    private void ResetForm()
    {
        ClearFieldErrors();
        DeleteUnsavedPhoto();
        NewReceiptPath = null;
        RemoveReceipt = false;
        EditingTransaction = null;
        Description = string.Empty;
        AmountText = string.Empty;
        Notes = null;
        Date = DateTime.Today;
        SelectedType = null;
        SelectedCategory = null;
    }
}
