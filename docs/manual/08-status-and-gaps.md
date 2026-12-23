# 8. What is done, what is not, and the known gaps

*Describes commit `486a7a8`.*

No marketing. This is the state of the code, with the evidence for each claim.

## 8.1 What is done and exercised

| Area | Evidence |
| --- | --- |
| Database schema | 93 tables, applied by CI on every push, table count asserted against the schema file, reconciliation must return zero rows |
| The till, end to end | `EfSaleWriteRepository` writes the invoice, lines, batch costs, stock, payments, credit and journal entry in one transaction; `SaleWriteRepositoryTests`, `SaleRepositoryTests`, `SaleWriteIdempotencyTests`, `SalesFlowTests`, `MoneyScreensTests` |
| Returns | prorated refunds, restock flag, cash and credit refunds, journal entry; `SalesReturnWriteRepositoryTests`, `ReturnCountRecallTests` |
| Goods receiving | batch creation, landed cost with bonus units, supplier ledger, purchase-order status, journal entry; `ReceivingWriteRepositoryTests`, `ReceivingAndQuarantineTests` |
| Shifts and cash | open, pay in/out, expense, close with expected cash and variance; `ShiftRepositoryTests`, `ShiftCloseTests`, `OpenShiftCollisionTests` |
| Stock counts | snapshot, four-eyes approval, recount chain, permission checks; `StockCountWriteRepositoryTests`, `StockCountApprovalTests`, `StockCountHistoryTests` |
| Item import | one classifier shared by the screen, the API and the command-line tool; `ItemImportWriterTests`, `OwnerFileImportTests`, `ImportOpeningStockTests` |
| Sign-in and permissions | Argon2id, lockout, session revocation, branch scoping; `LoginHandlerTests`, `IdentitySecurityTests`, `AuthEndpointTests`, `PermissionGrants` |
| Prescriptions and the controlled register | recording, validating, dispensing, register rows; `PrescriptionsTests`, `PatientsTests`, `ProductCardTests` |
| Tests | **648 test methods**: 445 unit (`tests/Pharmacy.UnitTests`) and 203 integration (`tests/Pharmacy.IntegrationTests`, real PostgreSQL) |
| API | 130 routes across 42 controllers, 112 `RequirePermission` attributes over 25 permissions, RFC 9457 errors on the newer controllers |
| Installer | `windows-clean-install.yml` runs the guide's steps on a clean Windows runner twice (idempotency), imports a file, opens the till, reads the row counts with `psql`, then backs up, breaks a barcode, restores and proves `pms_app` still cannot delete from `audit_logs` |

## 8.2 What is half done

**The move off the API.** Nine screens are fully in-process, one is mixed, seventeen still need the
server. `docs/conversion-notes.md` calls the fallback in `SaleGateway` temporary and says it cannot
ship: a pharmacy with a wrong connection string gets a program that half works against a server that
does not exist. That fallback is still there.

**Permissions.** The API enforces 25 permissions; the in-process paths enforce six
(`inventory.adjust`, `inventory.approve_adjustment`, `purchases.receive`, `sales.refund`,
`finance.manage_payments`, `medicines.edit`). `docs/api-deletion-checklist.md` is a table of every
permission with the in-process home it lacks, and it is why the API cannot be deleted yet. A user
without `customers.manage` cannot be stopped from editing a customer by any in-process rule, because
that screen is server-only.

**The books.** Three of eight money flows post a journal entry (5.11). Expenses, supplier payments,
customer receipts, delivery, shift variance and stock-count adjustments move money and stock and never
reach the general ledger.

**The screens that read well but write nowhere.** Delivery stores a fee and a COD amount and settles
neither. `payment_allocations` is never written, so a payment is never tied to an invoice. `attachments`
is never written, so no prescription or supplier invoice has a scanned copy.

## 8.3 What is not built

- **User management.** The API has `GET/POST/PUT /api/v1/users` and `GET /api/v1/roles`; no screen calls
  them. A pharmacy adds a cashier with `psql` or not at all.
- **The owner read-only summary.** The middleware names `GET /api/v1/overview/summary`; no controller
  implements it.
- **Receipt printing.** The sale screen prints nothing. Only barcode labels print.
- **Drug-interaction checking.** `interaction_rules`, `dispensing_checks` and
  `interaction_dataset_versions` exist and nothing fills or reads them.
- **Insurance, loyalty, e-invoicing, serialised traceability, label templates, stock reservations, lost
  sales, drawer handovers, approval requests, notifications.** Tables exist, code does not.
- **A second branch.** The schema supports it; nothing creates one.
- **A dispense that moves stock by itself.** Stock leaves the shelf when the medicine is paid for, so the
  sale writes the movement and the dispense records the clinical fact - the prescription, its lines, the
  refill count, the batch on the sale line, and the register entry when the medicine is controlled. There is
  exactly one movement per unit that leaves the shelf, and a second one from the dispense would double-count
  every dispensed sale. The case this leaves open: a prescription dispensed with **no paid sale** - insurance,
  a free clinic, a replacement - has no sale to take the stock, so that path would have to move it itself and
  today nothing does. It is not built because no such path exists yet; when one is added it owns its own
  movement, and `EfPrescriptionDispenseRepository` is where it belongs.
- **A quick-PIN lock screen** (the login screen's lock is not built).
- **The single-exe build** (7.3).
- **A working management side on an installed machine** — the largest item, and the one a pharmacist
  would notice first.

## 8.4 Known defects, as the repository lists them

`docs/defects.md` holds 27 numbered defects plus three unverified ones. Open at this commit:

| # | Defect |
| --- | --- |
| 11 | The credit tender has no customer picker on the till |
| 12 | Placeholder menu entries (shortages, suppliers, finance) open empty screens |
| 13 | Duplicate buttons on the sale action row |
| 14 | Raw enum codes shown in status and method columns |
| 15 | Label field rules on the barcode label |
| 16 | Conflict markers left in a workflow file on `feat/patient-card` |
| 18 | Seed data does not reconcile across screens |
| 19 | The receipt print still lists the old tenders |
| 23 | Conflict markers reached committed files on three branches; a CI guard is in place but stays open until a marker-carrying branch fails it |

Fixed but **not verified by a capture** (`fixed, unverified`): 1, 2, 3, 4, 5, 6, 8, 10, 20, 21, 24.
Partly done: 7 (Material 3 applied as a system). Unverified and open: D25 (an Arabic text field in a
dialog sits hard against the left edge), D26 (raw enum codes on the prescriptions list), D27 (Arabic
direction in the prescription dialog's dose columns).

## 8.5 Where the repository contradicts itself

| Claim in the repository | What the code says |
| --- | --- |
| `README.md`: "a .NET 10 C#/WPF desktop client with an ASP.NET Core API over PostgreSQL" | True, but incomplete in a way that matters: the desktop is moving off the API, and most screens that still use it cannot work on an installed machine. `docs/conversion-notes.md` describes the move; the README does not mention it. |
| `docs/phase-1.md`: the table count "must print 90" | 93 tables. The schema file is the authority and CI counts it. |
| `docs/backup-restore.md`: "89 for the current schema" | 93. |
| `docs/phase-2-3.md`: "37 RBAC permissions" | 39 in the seeder's catalogue. |
| `docs/screens.md`: "the fifteen screens of section 11, plus the expiry screen" | Thirty menu entries, two extra screens without a menu entry, three placeholders. `docs/screens.md` itself lists 18 numbered screens and then six basic-data screens, which is already more than fifteen. |
| `docs/api-reference.md` | The supplier-returns row and the batch-recall row are joined into one table row, so the recall route looks malformed. Two rows also describe `POST /supplier-returns` twice. |
| `docs/api-reference.md` and the middleware: owner tokens are limited to `GET /api/v1/overview/summary` | That route does not exist. |
| `docs/screens.md`: "creating and editing products is still API-only" | Half right: the Products screen has New and Edit commands; they call the API. |
| `src/Pharmacy.Desktop.Core/Data/EmbeddedEngine.cs` comment: the binaries sit "inside the single file, in the packaged build" | Only the SQL scripts are embedded. The PostgreSQL binaries are copied into `pgsql\` beside the exe by `build-portable.ps1`. |
| `Pharmacy.sln` | `tools/Pharmacy.Admin` and `tools/Pharmacy.Importer` are not in it, so a solution build does not build them. |
| `docs/defects.md` and `docs/screens.md`: the return accepts "cash, InstaPay, wallet or credit" | In-process: cash or credit only. API: all four. |

## 8.6 How to check anything in this manual

```bash
# what the code is at right now
git log -1 --format='%H %ad %s'

# the tables, and the count CI asserts
grep -c '^CREATE TABLE' database/02_Database_Schema_PostgreSQL.sql

# the permission attributes on the API
grep -rn 'RequirePermission("' --include=*.cs src/Pharmacy.Api | wc -l

# the in-process permission checks
grep -rn 'InProcessPermissions' --include=*.cs src/ | grep -v 'InProcessPermissions.cs'

# every journal posting site
grep -rn 'journal.PostAsync' --include=*.cs src/

# every screen, and whether it takes a database gateway
grep -n 'navigation.Register' src/Pharmacy.Desktop/ModuleRegistry.cs

# the menu itself
sed -n '/MenuDefinition =/,/];/p' src/Pharmacy.Desktop.Core/Modules/Shell/ShellViewModel.cs

# tests
grep -rc '\[Fact\]\|\[Theory\]' tests/Pharmacy.UnitTests/*.cs | awk -F: '{s+=$2} END {print s}'
grep -rc '\[Fact\]\|\[Theory\]' tests/Pharmacy.IntegrationTests/*.cs | awk -F: '{s+=$2} END {print s}'

# the books, on a live database
psql -h localhost -U postgres -d pms -tAf database/verify/reconciliation.sql
psql -h localhost -U postgres -d pms -c "select source_type, count(*) from journal_entries group by 1"
```

If a claim here and a claim in `docs/*.md` disagree, run the command above and trust the output.

## 8.7 If someone is picking this up

1. **Read `src/Pharmacy.Desktop/ModuleRegistry.cs` first.** It is the whole program's wiring in 176
   lines, and it tells you at a glance which screens are local and which are not.
2. **Finish the conversion, or install the API.** Either path fixes the biggest gap. Installing the API
   as a Windows service is a day's work and makes 17 screens usable; converting the remaining screens
   in-process removes the API and needs the permission work in `docs/api-deletion-checklist.md` first.
3. **Do not add a money flow without deciding its journal entry.** 5.11 is the checklist.
4. **Keep the reconciliation query honest.** If a new write touches `stock_balances`, it must write a
   `stock_movements` row in the same transaction, or `STOCK_DRIFT` will fire in CI.
5. **Do not trust a screen's screenshot as proof of a write.** Most screenshots come from
   `DemoApiClient` (in-memory data), not from the database. The frames that prove a real write are the
   ones the clean-install and portable workflows assert: sign-in, import, and the till.
