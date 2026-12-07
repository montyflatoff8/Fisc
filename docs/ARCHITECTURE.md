# Fisc – Developer Documentation

How the code is organised, how data moves through it, and where each piece lives.
Setup steps are in the [README](../README.md).

- [1. The big picture](#1-the-big-picture)
- [2. Project structure](#2-project-structure)
- [3. FiscApp (MAUI) layers](#3-fiscapp-maui-layers)
- [4. FiscApi layers](#4-fiscapi-layers)
- [5. Data flow: loading the list](#5-data-flow-loading-the-list)
- [6. Data flow: saving a transaction with a receipt](#6-data-flow-saving-a-transaction-with-a-receipt)
- [7. Data flow: offline save and sync](#7-data-flow-offline-save-and-sync)
- [8. Security](#8-security)
- [9. Error handling](#9-error-handling)
- [10. Testing](#10-testing)

---

## 1. The big picture

```mermaid
flowchart LR
    subgraph Phone["Android emulator"]
        App["FiscApp<br/>.NET MAUI, MVVM"]
        SQLite[("fisc.db3<br/>SQLite: cache + sync queue")]
        Photos[("receipts/<br/>photos not yet uploaded")]
        App --- SQLite
        App --- Photos
    end

    subgraph PC["Developer PC"]
        Api["FiscApi<br/>ASP.NET Core Web API"]
        Db[("SQL Server in Docker<br/>or Data/transactions.json")]
        Files[("Data/receipts/<br/>receipt images")]
        Api --- Db
        Api --- Files
    end

    App -- "HTTPS (10.0.2.2:7008)<br/>JWT Bearer token on writes" --> Api
```

- **FiscApp** is the only thing the user touches. It never talks to the database directly.
- **FiscApi** owns the data: transactions in SQL Server (or a JSON file), receipt images as files.
- **On the phone**, SQLite keeps the last list from the API (so it shows offline) and a queue of changes waiting to sync.

---

## 2. Project structure

```
Fisc/
├── Fisc.slnx                     One solution with all four projects
├── docs/ARCHITECTURE.md          This file
│
├── FiscApp/                      .NET MAUI app
│   ├── MainPage.xaml(.cs)        Transaction list + add/edit form + offline banner
│   ├── Pages/                    Budget, Reports, LoginPage, ReceiptPage
│   ├── ViewModels/               One ViewModel per page (CommunityToolkit.Mvvm)
│   ├── Models/                   Transaction, BudgetCategory, SyncState, …
│   │   └── Api/                  DTOs that mirror the API's JSON + mappings
│   ├── Services/
│   │   ├── Api/                  TransactionApiClient, ApiResult, ApiSettings
│   │   ├── Auth/                 AuthService, SecureTokenStore, AuthTokenHandler
│   │   ├── Offline/              SyncService, SqliteLocalTransactionStore, ConnectivityService
│   │   ├── Receipts/             ReceiptPhotoService (camera, gallery, permissions)
│   │   └── Interfaces/           Every service is used through an interface (DI)
│   ├── Platforms/Android/        AndroidManifest.xml (camera, network permissions)
│   └── MauiProgram.cs            Dependency injection registrations
│
├── FiscApi/                      ASP.NET Core Web API
│   ├── Controllers/              AuthController, TransactionsController, ReceiptsController
│   ├── Services/                 TransactionService, ReceiptService, ReceiptRules, FileReceiptStorage
│   ├── Repositories/             ITransactionRepository → Json / Sql implementations
│   ├── Data/                     FiscDbContext (EF Core)
│   ├── Migrations/               InitialCreate, AddReceiptToTransactions
│   ├── DTOs/                     Request/response shapes + mappings
│   ├── Authentication/           JwtTokenService, DemoUserStore
│   ├── postman/                  Postman collection + environment
│   └── Program.cs                DI, auth, pipeline
│
├── FiscApi.Tests/                xUnit: unit (Moq) + integration (WebApplicationFactory)
└── FiscApp.Tests/                xUnit: offline sync rules + SQLite store
```

---

## 3. FiscApp (MAUI) layers

```mermaid
flowchart TB
    View["View (XAML)<br/>MainPage, ReceiptPage, LoginPage"]
    VM["ViewModel<br/>MainViewModel, ReceiptViewModel, LoginViewModel"]
    subgraph Services["Services (injected through interfaces)"]
        ApiClient["ITransactionApiClient"]
        Auth["IAuthService"]
        Sync["ISyncService"]
        Photo["IReceiptPhotoService"]
        Conn["IConnectivityService"]
        Store["IFinanceDataStore<br/>(shared ObservableCollections)"]
    end
    Local["ILocalTransactionStore<br/>(SQLite)"]

    View -- "Bindings + Commands" --> VM
    VM -- "AlertRequested / ConfirmRequested events" --> View
    VM --> ApiClient & Auth & Sync & Photo & Conn & Store
    Sync --> ApiClient
    Sync --> Local
```

**MVVM rules the app follows**

- **Views** only bind to properties and commands. The code-behind just sets `BindingContext` and connects the ViewModel's dialog events to `DisplayAlertAsync` / `DisplayActionSheetAsync`.
- **ViewModels** never call `DisplayAlert` or MAUI device APIs directly. They raise events (`AlertRequested`, `ConfirmRequested`) and call services through interfaces, so they can be tested.
- **Services** are registered in `MauiProgram.cs`: singletons for shared state (data store, sync queue, token store), transient for pages and ViewModels.

**Key components**

| Component | Responsibility |
|---|---|
| `MainViewModel` | The list, the add/edit form, receipt buttons, the offline banner, Sync now, swipe/long-press gestures |
| `TransactionApiClient` | Every HTTP call to `api/transactions` and `.../receipt`. Turns 4xx into `ApiResult`; only "no answer" throws |
| `AuthTokenHandler` | Adds `Authorization: Bearer <token>` to every API request |
| `SecureTokenStore` | Token + expiry in `SecureStorage` (encrypted by Android) |
| `ReceiptPhotoService` | Camera permission, `MediaPicker` capture/pick, resize to 1600 px, copy into app storage |
| `SyncService` | Queues offline changes, merges them, sends them in order, handles every failure |
| `SqliteLocalTransactionStore` | Two SQLite tables: `CachedTransactions` and `PendingChanges` |
| `ConnectivityService` | Raises an event only when the phone really goes offline or comes back |

---

## 4. FiscApi layers

```mermaid
flowchart LR
    Req["HTTPS request"] --> MW["Middleware<br/>exception handler → HTTPS redirect →<br/>JWT authentication → authorization"]
    MW --> C1["TransactionsController"] --> S1["TransactionService<br/>(duplicate rule, income rule)"] --> R["ITransactionRepository"]
    MW --> C2["ReceiptsController"] --> S2["ReceiptService<br/>(ReceiptRules)"]
    S2 --> R
    S2 --> FS["IReceiptStorage<br/>FileReceiptStorage"]
    S1 --> FS
    R --> J["JsonTransactionRepository"]
    R --> Q["SqlTransactionRepository<br/>(EF Core → SQL Server)"]
```

- **Controllers** only map a service result to an HTTP status code. No business rules, no try/catch.
- **Services** hold the rules: no duplicate transactions (409), income has no category, receipts must be real JPEG/PNG under 5 MB.
- **Repositories** are swappable with one setting, `DataSource:Provider` (`Json` or `SqlServer`).
- **Receipt images** are files in `Data/receipts/{id}.jpg|png`. The database only stores `HasReceipt` and the image type.

---

## 5. Data flow: loading the list

```mermaid
sequenceDiagram
    participant U as User
    participant VM as MainViewModel
    participant S as SyncService
    participant API as FiscApi
    participant DB as SQLite

    U->>VM: Opens the page / pulls to refresh
    alt Online
        VM->>S: Any queued changes? Sync them first
        VM->>API: GET api/transactions
        API-->>VM: 200 + list
        VM->>S: GetLocalTransactions(list)
        S->>DB: Save list as the offline cache
    else Offline or API unreachable
        VM->>S: GetLocalTransactions(null)
        S->>DB: Read the cached list
    end
    S->>DB: Read queued changes
    S-->>VM: Cached/server list with queued changes applied
    VM-->>U: List shows, unsynced rows marked "Pending sync"
```

---

## 6. Data flow: saving a transaction with a receipt

```mermaid
sequenceDiagram
    participant U as User
    participant VM as MainViewModel
    participant P as ReceiptPhotoService
    participant API as FiscApi

    U->>VM: Take photo
    VM->>P: TakePhotoAsync()
    P->>P: Check/request camera permission
    alt Permission denied
        P-->>VM: PermissionDenied
        VM-->>U: Explain + offer Open Settings
    else Granted
        P->>P: Capture, resize to 1600 px, copy to app storage
        P-->>VM: Success(file path)
        VM-->>U: Thumbnail in the form
    end
    U->>VM: Save
    VM->>API: POST api/transactions (Bearer token)
    API-->>VM: 201 + id
    VM->>API: POST api/transactions/{id}/receipt (multipart, Bearer token)
    alt 204
        VM->>VM: Delete the phone's copy
    else 400 (not an image / too big)
        VM-->>U: "Receipt Not Saved" + reason
    else 401 / 5xx / connection lost
        VM->>VM: Queue the upload for the next sync
    end
```

---

## 7. Data flow: offline save and sync

```mermaid
flowchart TD
    Save["User saves or deletes"] --> Online{"Online, and nothing<br/>already queued for it?"}
    Online -- Yes --> Send["Send straight to the API"]
    Send -- "API unreachable" --> Queue
    Online -- No --> Queue["SyncService queues it in SQLite<br/>(merged with earlier changes)"]
    Queue --> Pending["Row shows 'Pending sync'<br/>Banner: 'N changes waiting'"]
    Pending --> Trigger{"Sync now tapped,<br/>back online, or page reloads"}
    Trigger --> Loop["Send queued changes, oldest first"]
    Loop --> R{"API answer"}
    R -- "2xx" --> Done["Remove from queue<br/>(Create: swap temporary id for real id)"]
    R -- "400 / 409" --> Attn["Mark 'Needs attention'<br/>skip its later changes, continue"]
    R -- "404" --> Drop["Drop its changes<br/>'deleted on the server'"]
    R -- "401" --> Login["Stop, open Log in,<br/>resume after login"]
    R -- "5xx / no connection" --> Stop["Stop, keep the rest for later"]
    Done --> Loop
    Attn --> Loop
    Drop --> Loop
```

**Merging rules** (so the API gets the fewest, correct requests):

| Queued offline | What is sent |
|---|---|
| Create, then edit | One `POST` with the latest values |
| Create, then delete | Nothing (and the photo file is removed) |
| Edit, then delete | Only the `DELETE` |
| Photo, then a newer photo | Only the newer photo |

Transactions created offline get **temporary negative ids** (-1, -2, …). When the `POST` succeeds, the real id is written onto every later queued change, so a queued receipt uploads to the right transaction.

---

## 8. Security

| Concern | How it's handled |
|---|---|
| **Encryption in transit** | Every call uses HTTPS (`https://10.0.2.2:7008/`). The API redirects HTTP to HTTPS. In Debug only, the app trusts the local `CN=localhost` dev certificate (`DevCertificateHandler`, compiled out of Release) |
| **Authentication** | `POST api/auth/login` returns a JWT (HMAC-SHA256, 60 minutes). The demo password is hashed with ASP.NET Core's `PasswordHasher` |
| **Authorization** | Creating, editing, deleting and receipt upload/removal need the `TransactionWrite` policy (a valid token). Reads are public |
| **Token storage** | `SecureStorage` (Android Keystore), never in plain files or logs |
| **Expired token** | A 401 clears the token and opens Log in. The form, or the sync queue, is kept |
| **Uploads** | Type, size and file signature are checked on the server (`ReceiptRules`), not just trusted from the client |
| **Secrets** | Signing key, SQL password and demo password live in User Secrets / `.env`, never in Git |
| **Logging** | Never logs passwords, tokens, the connection string, or transaction details |

---

## 9. Error handling

| Situation | What the user sees |
|---|---|
| API stopped / no network | Offline banner; changes are saved on the phone |
| 400 validation error | Message under the matching form field |
| 409 duplicate | "Duplicate Transaction" alert (or "Needs attention" if it came from a sync) |
| 401 | Log in page, with the reason |
| Camera permission denied | Explanation + **Open Settings** |
| No camera | **Take photo** hidden; gallery still works |
| Camera / picker cancelled | Nothing changes |
| Receipt too big or not an image | "Receipt Not Saved" with the server's reason |
| Receipt viewed while offline | "You're offline…" on the receipt page |

---

## 10. Testing

| Project | Type | What it covers |
|---|---|---|
| `FiscApi.Tests/Unit` | Unit (xUnit + Moq) | `TransactionService` rules, `ReceiptService`, `ReceiptRules` (type, size, signature) |
| `FiscApi.Tests/Integration` | Integration (`WebApplicationFactory`) | The real API in memory over HTTP: login, 401 without a token, 201/400/404/409, receipt upload/download/delete |
| `FiscApp.Tests` | Unit + integration with real SQLite | Sync merging, temporary ids, every sync failure path, the offline list view, SQLite surviving a reopen |
| `FiscApi/postman` | API tests (Postman CLI) | Every endpoint end to end against the running API |

```powershell
dotnet test FiscApi.Tests
dotnet test FiscApp.Tests
```
