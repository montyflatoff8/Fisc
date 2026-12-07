# Fisc

A personal finance tracker: a .NET MAUI app (**FiscApp**) backed by an ASP.NET Core Web API (**FiscApi**) with SQL Server in Docker.

```
Fisc/
├── Fisc.slnx         One solution with all four projects
├── docs/             Developer documentation (architecture, data flow, diagrams)
├── FiscApp/          .NET MAUI app (MVVM, CommunityToolkit.Mvvm, LiveCharts, SQLite)
├── FiscApi/          ASP.NET Core Web API (JWT auth, EF Core, SQL Server in Docker or a JSON file)
├── FiscApp.Tests/    Offline sync tests (xUnit, Moq)
└── FiscApi.Tests/    API unit + integration tests (xUnit, Moq, WebApplicationFactory)
```

```
FiscApp (Android emulator)
   │  HTTPS, "Authorization: Bearer <token>" on writes
   ▼
FiscApi → TransactionService → JSON file or SQL Server (Docker)
```

**Developer documentation:** [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) covers the project structure, MVVM layers, data flow diagrams for loading, saving with a receipt and offline sync, security, error handling and testing.

## Run it

1. **Start the API.** Follow [FiscApi/README.md](FiscApi/README.md#run-it-from-a-fresh-clone): trust the dev certificate, copy `.env.example` to `.env`, set User Secrets, then from the `FiscApi` folder run `dotnet run --launch-profile https`.
2. **Start the app.** Open `Fisc.slnx` in Visual Studio, set **FiscApp** as the startup project, pick an Android emulator, and press **F5** (Debug build). Details: [FiscApp/README.md](FiscApp/README.md).
3. **Log in** with the demo credentials below.

## Demo credentials

| Username | Password |
|---|---|
| `demo` | `FiscDemo2026!` |

There is one demo account and no registration. The password isn't stored in the repo: the API reads it from User Secrets, which you set in [step 3 of the API setup](FiscApi/README.md#3-store-the-secrets-in-user-secrets). Use the value above there so these credentials work.

## Final project features

1. **Receipt photos** (camera and gallery), stored by the API: see [FiscApp/README.md](FiscApp/README.md#receipt-photos) and [FiscApi/README.md](FiscApi/README.md#receipts).
2. **Offline save and sync** with SQLite: see [FiscApp/README.md](FiscApp/README.md#offline-save-and-sync).

## Tests

| Project | Type | Covers |
|---|---|---|
| `FiscApi.Tests` | xUnit unit tests (Moq) + integration tests (`WebApplicationFactory`) | Business rules, receipt upload rules, every endpoint over HTTP including 401s without a token |
| `FiscApp.Tests` | xUnit unit tests + real SQLite | Offline queue merging, sync failure paths (401, 400/409, 404, connection lost), the SQLite store |
| `FiscApi/postman` | Postman collection (Postman CLI) | Every endpoint, including receipts, against the running API |

Run them from the repo root:

```powershell
dotnet test FiscApi.Tests
dotnet test FiscApp.Tests
```

## AI Use Note

<!-- Write this section in your own words before submitting. The prompts below are a guide; delete them when done. -->

- **Tools used:** _e.g. Claude Code (Anthropic) inside the Claude desktop app._
- **What I used it for:** _e.g. planning the two features, generating first drafts of the sync service, receipt endpoints and tests, debugging the emulator deploy error, writing documentation._
- **What I did myself:** _e.g. chose the features and wrote the proposal, reviewed and tested every change, ran the app on the emulator, decided on …_
- **How I checked the AI's work:** _e.g. read through each file, ran the 71 automated tests and the Postman collection, tested the camera and offline flows on the emulator, fixed …_
- **What I learned:** _e.g. how MediaPicker and runtime permissions work, how to design an offline sync queue, how WebApplicationFactory runs an API in memory._

I can explain every part of this code; the [developer documentation](docs/ARCHITECTURE.md) is the map I use for that.

## History

Both projects were merged into this repo with their full commit history:
FiscApp from [montyflatoff8/Intro_Mobile](https://github.com/montyflatoff8/Intro_Mobile/tree/main/FiscApp) and FiscApi from [montyflatoff8/FiscApi](https://github.com/montyflatoff8/FiscApi).
