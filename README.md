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

When creating this application, I employed the help of Claude AI, specifically Claude Code. My process was methodically engineered so that I can maximize the coding ability of Claude, while also learning the code itself along the way. Before I even began prompting it for code, I detailed git structures such as commit message structure, Pull request description structure, and a list of coding standards and principles I would like it to follow when building. I added to this as the semester went on, given that this is a semester-long build and I learned how to better use the tools along the way. I did end up refactoring the codebase a couple times as well. Once I had the structures and principles in place I felt comfortable with Claude putting its generated code into the application files. The process would go as follows:
1)	Give it the requirements for the next build item/feature, being sure to emphasize any necessary structural exceptions, as well as asking it to explain to me where the changes were made, what they mean, and why they were made that way.
2)	Analyzing the changes made to the app one commit at a time in order to understand the sequence of building choices and changes. 
3)	Ask follow up questions or request changes if necessary. If changes were made that I requested, repeat the process.
4)	I connected Claude Code to my github repository so it could commit, push, and create and watch PRs for me, although I decided I wanted to control the pull request part in github myself.

After most of the application was built, I would ask it to explain the application to me as if I was a new learner, and as the builder myself to verify the structure and flow was what I expected. Overall, Claude assisted me greatly on this project, and I believe it is for the better. I was able to learn how to build an MVVM mobile app using Microsoft technologies and utilize other coding practices and architectural practices I learned throughout the semester to get the product I wanted. The level of control I gained as a developer, while also maximizing my use of time was astounding.


I can explain every part of this code; the [developer documentation](docs/ARCHITECTURE.md) is the map I use for that.

## History

Both projects were merged into this repo with their full commit history:
FiscApp from [montyflatoff8/Intro_Mobile](https://github.com/montyflatoff8/Intro_Mobile/tree/main/FiscApp) and FiscApi from [montyflatoff8/FiscApi](https://github.com/montyflatoff8/FiscApi).
