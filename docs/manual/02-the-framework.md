# 2. The framework, explained

*Describes commit `486a7a8`.*

This chapter assumes you can read C#: classes, interfaces, `async`/`await`, LINQ. It assumes you have
never written a desktop program and do not know what WPF, EF Core or dependency injection are. Every
statement here points at a file in this repository so you can check it.

## 2.1 What .NET is

.NET is a runtime plus a standard library. You compile C# into an assembly (a `.dll`), and the .NET
runtime executes it. Two different things get called ".NET" and they are worth separating:

- **The SDK** (`dotnet`) compiles and packages. The installer downloads the SDK because it has to
  build the program on the pharmacy's machine.
- **The runtime** runs the finished program. A *self-contained* publish carries the runtime inside the
  output, so the machine needs nothing installed.

Each project declares a **target framework** (TFM) in its `.csproj`:

| TFM | Used by | What it means |
| --- | --- | --- |
| `net10.0` | Domain, Contracts, Application, Infrastructure, Api, Desktop.Core, Seeding, tools | Plain .NET 10, runs on Windows and Linux |
| `net10.0-windows` | `src/Pharmacy.Desktop` | .NET 10 plus the Windows-only APIs. `UseWPF` is what adds them. |

That split is deliberate and it is the single most useful design decision in the solution: **all the
logic lives in `net10.0` assemblies**, so the 445 unit tests run on a Linux CI machine with no display.
Only `Pharmacy.Desktop` needs Windows, and it holds almost no logic.

`Directory.Build.props` sets `Nullable enable`, `ImplicitUsings enable`, `LangVersion latest` for every
project. `Directory.Packages.props` pins every NuGet package version in one place (central package
management), so a version is changed once, not per project. The packages that matter:

| Package | What it does here |
| --- | --- |
| `Microsoft.EntityFrameworkCore` 10.0.16 | the database toolkit (2.5) |
| `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 | the PostgreSQL driver EF Core sits on |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | validates the bearer token on the API |
| `Konscious.Security.Cryptography.Argon2` | password hashing (Argon2id) |
| `xunit`, `Microsoft.NET.Test.Sdk` | the test frameworks |

There is **no Dapper** and no other data mapper. Reads and writes are either EF Core entity operations
or raw SQL through `db.Database.SqlQuery<T>` and `ExecuteSqlInterpolatedAsync`.

## 2.2 What WPF is

WPF (Windows Presentation Foundation) is Microsoft's desktop UI framework for Windows. You describe
the interface in **XAML** — XML that names controls — and a matching C# file (code-behind) that holds
only what cannot be expressed in markup.

```xml
<!-- src/Pharmacy.Desktop/Views/SaleView.xaml (abridged) -->
<DataGrid ItemsSource="{Binding Lines}" SelectedItem="{Binding SelectedLine}" />
<Button Content="Pay (F9)" Command="{Binding PayCommand}" />
```

Three ideas make XAML work:

1. **The visual tree.** Controls nest inside panels (`Grid`, `StackPanel`, `DockPanel`). Layout is
   computed from the tree, not from pixel positions.
2. **Data binding.** `{Binding Lines}` means "read the `Lines` property of my `DataContext`, and
   update the control when it changes". `{Binding PayCommand}` means "run this command when the button
   is pressed".
3. **`DataContext`.** Every element has one, inherited from its parent. The convention here is that a
   window or view sets `DataContext = new SomeViewModel(...)` once, and every binding below it resolves
   against that object. That is the whole trick: the XAML knows nothing about the database, and the
   view model knows nothing about buttons.

Styling lives in one file, `src/Pharmacy.Desktop/Themes/Classic.xaml`: colours, fonts, row heights,
control templates. A screen's XAML carries layout only. `docs/ui-spec.md` is the design authority for
those tokens and `docs/ui-system.md` describes the four-region screen template
(`HeaderContent`, `MainContent`, `TotalsContent`, `ActionContent`) that `Views/Controls/ScreenLayout.cs`
provides.

Small classes convert values for display: `TextFlowDirectionConverter` makes a cell containing Arabic
read right-to-left while the rest of the row stays left-to-right, `InverseBooleanToVisibilityConverter`
hides what a user's permissions do not cover, `ClinicalLabelConverter` turns a stored code such as
`SCHEDULE_2` into words.

Keyboard handling is real code, not XAML: `Modules/Sales/SaleKeyMap.cs` and `SaleGridNavigation.cs`
map F2 (search), F3 (customer), F4 (discount), F6 (alternatives), F8 (hold), F9 (pay), Delete, and
Enter-on-the-code-column to commands.

## 2.3 What a view model is, and why MVVM

A **view model** is a plain C# object that holds what the screen shows and the commands it can run.
The pattern (Model–View–ViewModel) says:

- the **Model** is the data (here: rows from PostgreSQL, or DTOs from the API);
- the **View** is XAML and nothing else;
- the **ViewModel** is the state and the actions, testable with no window.

The base class is `ObservableObject` in `src/Pharmacy.Desktop.Core/Infrastructure/Mvvm.cs`:

```csharp
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { /* set, raise PropertyChanged, return whether it changed */ }
}
```

When `SetProperty` raises `PropertyChanged` for `Lines`, every control bound to `Lines` re-reads it.
That is the entire update mechanism — no manual refresh calls.

Commands are the same idea for actions: `RelayCommand`, `RelayCommand<T>` and `AsyncRelayCommand`
implement `ICommand`, so a `Button.Command` can point at a method and the button disables itself when
`CanExecute` returns false.

Why it matters here: `SaleViewModel` (the till) can be constructed with a fake API client and a fake
repository and driven through a whole sale in a unit test, on Linux, in milliseconds. That is what
`tests/Pharmacy.UnitTests/SaleViewModelTests.cs` does.

## 2.4 What EF Core is doing here

EF Core is an object–relational mapper: it turns C# objects into SQL. This repository uses it in two
different ways, and knowing which is which saves a lot of confusion.

**Use 1 — a typed connection with entity mapping.** `src/Pharmacy.Infrastructure/Persistence/PmsDbContext.cs`
maps the identity tables (`users`, `roles`, `permissions`, `branches`, `user_sessions`, `login_events`,
`audit_logs`, `system_settings`, `cash_containers`, …) to entity classes, one `ToTable` and
`HasColumnName` per property. Sign-in, password change, the seeder and the audit writer use this: they
load a `User`, change it, call `SaveChanges()`, and EF Core writes the `UPDATE`. `row_version` is
mapped `IsConcurrencyToken()`, so a stale save throws instead of silently overwriting somebody else's
edit.

**Use 2 — raw SQL for everything financial.** The sale, the return, the receipt, the shift, the stock
count: `EfSaleWriteRepository`, `EfSalesReturnWriteRepository`, `EfReceivingWriteRepository`,
`EfShiftRepository`, `EfStockCountWriteRepository` all run hand-written SQL:

```csharp
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                 reference_type, reference_id, created_by)
    VALUES ({request.BranchId}, {line.BatchId}, 'SALE', {-line.Quantity}, {line.UnitCost}, 'SALE',
            {saleId}, {request.UserId})
    """, cancellationToken);
```

`ExecuteSqlInterpolatedAsync` is not string concatenation: each `{value}` becomes a database parameter,
so it is injection-safe. This style was chosen because the money rules are several statements that
must run in one transaction with row locks (`SELECT … FOR UPDATE`), and expressing that as EF entity
graphs would hide the locks.

**There are no EF migrations.** The database is created by one SQL file,
`database/02_Database_Schema_PostgreSQL.sql`, then by numbered files in `database/migrations/`. EF Core
is used as a data-access library, not as a schema manager. That is a deliberate simplification: the
schema is one readable artifact a DBA can review.

**A transaction** is opened with `await db.Database.BeginTransactionAsync()` and committed at the end;
every money path rolls back on any refusal, so a sale that fails validation leaves no invoice, no
stock movement and no journal entry behind.

## 2.5 What dependency injection is, and how it is done here

Dependency injection means: a class asks for what it needs in its constructor instead of constructing
it. `EfSaleWriteRepository(PmsDbContext db)` does not create a database connection; it is handed one.

**The API** uses the standard .NET container:

```csharp
// src/Pharmacy.Api/Program.cs
builder.Services.AddInfrastructure(connectionString, jwtOptions);   // DbContext, hashers, token service
builder.Services.AddScoped<LoginHandler>();
builder.Services.AddControllers();
```

Controllers then take `PmsDbContext` and `ICurrentRequestContext` as constructor parameters and the
container supplies them per request.

**The desktop** does not use that container. WPF has no host, so `src/Pharmacy.Desktop/AppHost.cs`
is the composition root by hand: it reads configuration, builds the `PharmacyDatabase`, builds the
`HttpClient` and `ApiClient`, and exposes the session. `ModuleRegistry.Register(...)` then constructs
every screen's view model with exactly the collaborators it needs:

```csharp
navigation.Register(new ScreenDefinition("sales.pos", "menu.sales",
    () => new SaleView
    {
        DataContext = new SaleViewModel(apiClient, loc, AppHost.Sessions.Current?.FullName ?? string.Empty,
            new SaleGateway(apiClient,
                () => new EfSaleRepository(AppHost.Database.CreateContext()),
                AppHost.Session,
                () => new EfSaleWriteRepository(AppHost.Database.CreateContext())))
    }));
```

Read that once and you know the till's dependencies: the API client, the language table, the cashier's
name, and a gateway that prefers the database. The lambdas matter — a new `PmsDbContext` is created per
unit of work, so two screens never share a context.

## 2.6 Talking to the API

`IApiClient` (`src/Pharmacy.Desktop.Core/Infrastructure/IApiClient.cs`) is a long list of typed
methods: `CreateSaleAsync`, `GetCurrentShiftAsync`, `GetPageAsync`, `CreateReturnAsync`, and so on.
`ApiClient` implements them over one `HttpClient`, adding the bearer token from `SessionStore` and
turning a failure into an `ApiResult<T>` that carries either a value or an `ApiErrorBody` (code,
message, detail). Screens show the message; they never see an exception from HTTP.

`DemoApiClient` implements the same interface with in-memory data. That is what the screenshot harness
uses to photograph a screen that would otherwise need a server, and what the unit tests use.

## 2.7 Security pieces

- **Password hashing**: `Argon2idPasswordHasher` (`Konscious.Security.Cryptography.Argon2`). A plain
  password is never stored; the hash is in `users.password_hash`.
- **Sessions**: `POST /auth/login` writes a row in `user_sessions` with the **SHA-256 of the token**,
  not the token. Revoking a session is an `UPDATE`. `SessionAndBranchMiddleware` re-checks that row on
  every authenticated request, so disabling a user takes effect on their next click.
- **Tokens**: `JwtTokenService` issues a signed JWT carrying the user id, branch and permissions.
  `LoginHandler` (in Application) holds the rules that must not vary: five wrong passwords lock the
  account for fifteen minutes, a disabled account is refused, every attempt writes a `login_events` row.
  The desktop runs the same handler against its own database (`LocalSignIn`), which is why sign-in
  behaves identically with or without a server.
- **Permissions**: the string codes in `permissions.code`. The API enforces them with
  `[RequirePermission("sales.refund")]`; the in-process paths ask the database directly
  (`InProcessPermissions.HasAsync`). Hiding a button is never the enforcement.

## 2.8 The words this codebase uses

| Word | What it is | Example |
| --- | --- | --- |
| entity | a C# class mapped to a table | `Pharmacy.Domain/Modules/Identity/User.cs` |
| DTO | a plain record shaped for the wire | `Pharmacy.Contracts/V1/Auth/LoginResponse.cs` |
| repository | SQL for one concern | `EfSaleWriteRepository` |
| gateway | desktop adapter that picks in-process or HTTP | `SaleGateway` |
| view model | screen state and commands | `SaleViewModel` |
| screen id | the string that registers a screen | `sales.pos` |
| localisation key | the string looked up for a label | `menu.sales`, `prescription.title` |
| permission code | the string a role holds | `inventory.adjust` |
| document type | the prefix source for numbering | `SALE`, `CUSTOMER_RECEIPT` |
| movement type | the enum-like string in a ledger row | `SALE`, `CASH_REFUND`, `EXPENSE` |

## 2.9 Where to start reading

In this order, each is small and self-contained:

1. `src/Pharmacy.Domain/Rules/PricingRules.cs` — the arithmetic of a line and an invoice, with no
   database anywhere.
2. `src/Pharmacy.Desktop.Core/Modules/Login/LoginViewModel.cs` — a small screen: fields, a command, a
   result, a message.
3. `src/Pharmacy.Desktop.Core/Data/SaleGateway.cs` — the in-process/HTTP switch.
4. `src/Pharmacy.Infrastructure/Persistence/EfSaleWriteRepository.cs` — one sale, start to finish, in
   one transaction, including the journal entry.
5. `src/Pharmacy.Desktop/ModuleRegistry.cs` — every screen and what it is built from, in one file.
