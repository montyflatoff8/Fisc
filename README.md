# Fisc

A personal finance tracker: a .NET MAUI app (**FiscApp**) backed by an ASP.NET Core Web API (**FiscApi**) with SQL Server in Docker.

```
Fisc/
├── Fisc.slnx    One solution with both projects
├── FiscApp/     .NET MAUI app (MVVM, CommunityToolkit.Mvvm, LiveCharts)
└── FiscApi/     ASP.NET Core Web API (JWT auth, EF Core, SQL Server in Docker or a JSON file)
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

## History

Both projects were merged into this repo with their full commit history:
FiscApp from [montyflatoff8/Intro_Mobile](https://github.com/montyflatoff8/Intro_Mobile/tree/main/FiscApp) and FiscApi from [montyflatoff8/FiscApi](https://github.com/montyflatoff8/FiscApi).
