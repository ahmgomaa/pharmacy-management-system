# 1. What the program is

*Describes commit `2272844`.*

## The one paragraph

A pharmacy in Egypt sells medicine at a counter. It needs a till that prints an invoice, a stock
record that knows which batch and expiry date every box came from, a way to receive deliveries from
distributors and to return near-expiry stock, a register of controlled substances the law requires,
a shift that reconciles the cash drawer at the end of the day, and a way to pay suppliers and record
expenses. This program is that, for one branch of one pharmacy, running on a Windows PC with a
PostgreSQL database on the same machine. It speaks Arabic and English, and it works with no internet
connection once installed.

## Who uses it

The program seeds nine roles (`src/Pharmacy.Seeding/Seeder.cs`). Each role is a set of permission
strings such as `sales.refund` or `inventory.adjust`:

| Role | Who that is in a pharmacy | What they mainly do |
| --- | --- | --- |
| System Administrator | the owner's technical person | users, settings, backup |
| Pharmacist | behind the counter | dispensing, prescriptions, controlled register, approving counts |
| Cashier | the till | selling, taking payment, opening and closing a shift |
| Inventory Manager | the stock room | receiving, counts, adjustments, purchase orders |
| Pharmacy Manager | the manager | everything operational, approvals, prices |
| Purchasing Officer | buying | purchase orders, receiving |
| Accountant | the books | expenses, payments, profit |
| Auditor | a reviewer | read-only, including the audit log |
| Owner (read-only) | the owner from elsewhere | a branch summary over HTTPS, no writes |

The seeder creates three accounts on a fresh install — `admin`, `pharmacist`, `cashier` — because a
stock count with a difference needs a second person to approve it (the schema's
`CHECK (approved_by <> counted_by)`), and an install with one account could count but never approve.

## What it does, area by area

| Area | In the program |
| --- | --- |
| Selling | a point-of-sale screen with a barcode/code entry grid, batch selection, FEFO default, invoice discount, cash / InstaPay / wallet / credit tender, change, invoice numbering |
| Returns | find a receipt, choose quantities, mark lines restockable, refund to cash or the customer's account |
| Shifts and cash | open a shift with a counted float, pay in, pay out, book expenses against the drawer, close with counted cash and a variance |
| Stock | batches with expiry and landed cost, on-hand per batch, stock movements, stock counts with four-eyes approval, quarantine and recall, expiry worklist |
| Purchasing | purchase orders, goods receipts that create batches and stock, supplier returns (draft then posted), supplier payments, supplier balances |
| Clinical | prescriptions with items and refills, dispensing a receipt against a prescription, a patient card, and an append-only controlled-substance register |
| Catalogue | items, units and pack conversions, barcodes (including GS1 DataMatrix parsing), price history with a mandatory reason, suppliers' own item codes |
| Money | expenses by category, customer credit and receipts, the general ledger (journal entries) for the flows that post one |
| Reports | sales summary by day, stock on hand, profit, expiry, the controlled register |
| Admin | language, database connection shown to the user, barcode label printing, backup through the engine beside the program (or over the API when there is no engine), the audit log, the day-close sheet |

## The layers, and why each exists

The solution has nine projects plus two tools. The dependency direction is one way: outer layers know
inner layers, never the reverse.

| Project | Target | What it holds | Why it exists |
| --- | --- | --- | --- |
| `src/Pharmacy.Domain` | `net10.0` | Entities (`User`, `Branch`, `Money`, …) and pure rules (`PricingRules`, `FefoAllocator`, `ExpiryDatePolicy`, `Gs1Parser`, `InternalBarcode`, `ArabicNormalizer`, `BackupFilePolicy`) | The rules that must be identical everywhere — the tax maths, the FEFO order, what "expires this month" means — live in one place with no database and no UI, so they can be unit-tested in milliseconds. |
| `src/Pharmacy.Contracts` | `net10.0` | Request and response DTOs for the API, plus the error envelope | The shape of the wire. Shared so the desktop and the API cannot drift apart. |
| `src/Pharmacy.Application` | `net10.0` | Use cases and the interfaces they need (`ISaleRepository`, `ISaleWriteRepository`, `IShiftRepository`, `IPasswordHasher`, `ITokenIssuer`, …), the item-import classifier, `LoginHandler` | The "what happens when" layer. It states what a use case needs from storage as an interface, so the same use case runs against the API's context or the desktop's. |
| `src/Pharmacy.Infrastructure` | `net10.0` | `PmsDbContext`, every `Ef*Repository`, `JournalWriter`, `Argon2idPasswordHasher`, JWT issuing, `InProcessPermissions`, `AuditWriter` | The only place that knows SQL. Everything above it asks for data; this is where the query is written. |
| `src/Pharmacy.Api` | `net10.0` | ASP.NET Core host, controllers, middleware, `RequirePermissionAttribute`, backup service | The HTTP surface. Nothing in the desktop needs it to work: every screen reads and writes the terminal's own database, and the API is left as a fallback for a handful of paths and as the place the permission rules were first written. Whether it stays is undecided. |
| `src/Pharmacy.Desktop.Core` | `net10.0` | Every view model, the API client (`ApiClient`, `IApiClient`), the in-process gateways (`SaleGateway`, `ShiftGateway`, …), the local sign-in, the POS key map, printing helpers | All the screen logic, deliberately in a non-Windows assembly so 653 unit tests can run on Linux CI without a screen. |
| `src/Pharmacy.Desktop` | `net10.0-windows` | `App.xaml`, windows, XAML views, the theme, converters, `AppHost`, `ModuleRegistry`, the screenshot harness | Only what needs Windows: the visuals, the composition root, and the printing. |
| `src/Pharmacy.Seeding` | `net10.0` | `Seeder` — permissions, roles, branch, register, drawers, routes, categories, settings, users | A library, not a program, so the portable build (one exe) can seed itself on first run. |
| `tools/Pharmacy.Seeder` | `net10.0` | A console wrapper around `Seeder` | The installer and CI call it. |
| `tools/Pharmacy.Admin` | `net10.0` | Sets or resets the first administrator's password | The installer prompts for a password and this hashes it. |
| `tools/Pharmacy.Importer` | `net10.0` | Command-line item import | For a machine with no server and a file too large for the screen. |

`tools/Pharmacy.Admin` and `tools/Pharmacy.Importer` are **not in `Pharmacy.sln`**, so `dotnet build
Pharmacy.sln` does not build them; the installer and the docs call them with `dotnet run --project`.

## How a click reaches the database

Every screen follows the same path:

```
ShellWindow (menu)  ->  NavigationService.Select("sales.pos")
                    ->  the View (SaleView.xaml) with its DataContext = SaleViewModel
                    ->  a command on the view model (PayCommand)
                    ->  SaleGateway.CreateSaleAsync(...)
                    ->  EfSaleWriteRepository (SQL, one transaction)
                    ->  PostgreSQL
```

`SaleGateway` is the clearest example. It holds a repository factory and no HTTP client at all. The
first time it needs data it asks the database whether it can read (`CanReadAsync`). If yes, every
call goes in-process. If no, it **records why** in `UnavailableReason`, which the till shows on its
status line, and the screen refuses with that sentence instead of pretending: a silent fallback would
hide a misconfigured connection string behind a till that half works. The HTTP fallback this gateway
used to carry was removed.

Other gateways are simpler: `ShiftGateway`, `ReceivingGateway`, `ExpiryGateway`, `CatalogueGateway`
and `StockCountGateway` all take the same "repository factory + session" shape, and
`PrescriptionGateway` refuses in the same words when the terminal has no database. A handful of
writes keep an API call as a fallback for a copy that still points at a server (the product save,
batch quarantine, label data, delivery dispatch and delivery, supplier payment, the till's
prescription dispense); they are only reached when the in-process gateway is not configured. Two
writes still go to the API unconditionally: the setting value on the Settings screen, and
**Dispense refill** on the patient card.

### Which screens are which

This is the most important table in the manual, because it decides what a pharmacy actually gets:

| Path | Screens | Works with no API running? |
| --- | --- | --- |
| In-process, whole screen | 33 of the 36 screens: everything except Settings, the patient card and About | Yes |
| In-process except one write | Settings (the setting value is saved through the API), Patient card (**Dispense refill** posts through the API) | Everything but that write |
| Placeholder | About (`help.about`) | Opens an empty screen |

The Windows installer publishes only the desktop program. It sets up PostgreSQL and the program, not
the API, and that is now enough: on a machine installed from `docs/windows-install.md` every screen
opens and works, and the two writes named above are the only things that fail. The
`desktop-serverless-screenshots.yml` workflow captures every screen with `PMS_API_URL` pointed at a
closed port and records how many server calls the capture made, so a screen that still needed the
server would show it.

## The shape of a deployment

```
Windows PC
├── C:\PharmacyManagementSystem\app\Pharmacy.Desktop.exe     the program
├── C:\PharmacyManagementSystem\pgdata\                      the PostgreSQL cluster
├── C:\PharmacyManagementSystem\backups\                     pg_dump files
└── C:\ProgramData\PharmacyManagementSystem\client-settings.json   this terminal's database and printer
```

One branch (`MAIN`), one register (`POS-1`), three cash containers (the drawer, the pharmacy safe, the
owner's safe at home), one database named `pms`, one application role named `pms_app`. Multi-branch is
in the schema (`branches`, `branch_users`, `X-Branch-Id`) but nothing in the program creates a second
one.
