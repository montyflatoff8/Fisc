# Fisc

A personal finance tracker: a .NET MAUI app (**FiscApp**) backed by an ASP.NET Core Web API (**FiscApi**) with SQL Server in Docker.

```
Fisc/
├── Fisc.slnx    One solution with both projects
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

## Run it

1. **Start the API.** Follow [FiscApi/README.md](FiscApi/README.md#run-it-from-a-fresh-clone): trust the dev certificate, copy `.env.example` to `.env`, set User Secrets, then from the `FiscApi` folder run `dotnet run --launch-profile https`.
2. **Start the app.** Open `Fisc.slnx` in Visual Studio, set **FiscApp** as the startup project, pick an Android emulator, and press **F5** (Debug build). Details: [FiscApp/README.md](FiscApp/README.md).
3. **Log in** as `demo` with the demo password from the API's User Secrets.

## Final project features

1. **Receipt photos** (camera and gallery), stored by the API: see [FiscApp/README.md](FiscApp/README.md#receipt-photos) and [FiscApi/README.md](FiscApi/README.md#receipts).
2. **Offline save and sync** with SQLite: see [FiscApp/README.md](FiscApp/README.md#offline-save-and-sync).

Run all tests from the repo root:

```powershell
dotnet test FiscApi.Tests
dotnet test FiscApp.Tests
```

## History

Both projects were merged into this repo with their full commit history:
FiscApp from [montyflatoff8/Intro_Mobile](https://github.com/montyflatoff8/Intro_Mobile/tree/main/FiscApp) and FiscApi from [montyflatoff8/FiscApi](https://github.com/montyflatoff8/FiscApi).
