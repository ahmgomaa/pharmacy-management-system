# 6. The API

*Describes commit `486a7a8`.*

> **Held until the API's fate is decided.** This chapter describes the HTTP API as it was at `486a7a8`.
> Every screen now reads and writes the terminal's own database (chapter 4), so the API is no longer how
> the desktop gets its data, and whether it stays is undecided. Rather than rewrite it twice, it is left
> as written: its "17 of the 30 screens", its route counts and its shapes describe the API, not the
> program's path.

An ASP.NET Core service over the same PostgreSQL database. It is how 17 of the 30 screens work, it is
where the permission rules were first written, and it is the piece the Windows installer does not
install.

## 6.1 Running it

```bash
export ConnectionStrings__Pms='Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres'
export Jwt__Key='a-signing-key-at-least-32-characters-long'
dotnet run --project src/Pharmacy.Api --urls http://localhost:5443
```

| Setting | Environment variable | Default |
| --- | --- | --- |
| connection string | `ConnectionStrings__Pms` | `Host=localhost;…;Username=postgres;Password=postgres` |
| signing key | `Jwt__Key` | required outside Development/Testing; the host refuses to start without it |
| token lifetime | `Jwt__ExpiryMinutes` | 480 |
| `pg_dump` / `pg_restore` | `Backup__PgDumpPath`, `Backup__PgRestorePath` | looked up on `PATH` and in `C:\Program Files\PostgreSQL\*\bin` |

`src/Pharmacy.Api/Program.cs` is 58 lines: configuration, `AddInfrastructure`, `LoginHandler`,
controllers, JWT bearer validation, then the middleware chain.

## 6.2 Authentication and the request pipeline

```
POST /auth/login
  LoginHandler: find user -> active? -> locked? -> verify Argon2id -> count failures, lock at 5
  -> permissions from roles -> JWT -> SHA-256 of the token stored in user_sessions
  -> 200 { token, expiresAt, user, permissions, defaultBranchId }
```

Every other route except `GET /health*` needs `Authorization: Bearer <token>`. The pipeline, in order:

1. **`CorrelationIdMiddleware`** — accepts or mints `X-Correlation-Id` and puts it on the response, so a
   log line and a screen can be matched.
2. **`ExceptionHandlingMiddleware`** — a row-version clash becomes `409 ROW_VERSION_CONFLICT`; anything
   else becomes a `500 INTERNAL_ERROR` with no stack trace on the wire.
3. **Authentication** — validates signature, issuer, audience, lifetime.
4. **`SessionAndBranchMiddleware`** — loads the session row by the token's hash and refuses a revoked,
   expired or disabled one (`SESSION_REVOKED`); isolates `OWNER_READ_ONLY` tokens to
   `GET /api/v1/overview/summary` and logout; validates an `X-Branch-Id` header against `branch_users`
   (`BRANCH_ACCESS_DENIED`) and otherwise uses the token's branch.
5. **`RequirePermissionAttribute`** — checks the permission code and writes a `DENIED` row to
   `audit_logs` when it refuses.

The branch for a write is never taken from the request body: it comes from the session or from the
validated header.

Errors are RFC 9457 problem details with a `code` extension:

```json
{ "type": "about:blank", "title": "Conflict", "status": 409,
  "code": "OUT_OF_STOCK", "detail": "The batch holds 3.000 base units and the line needs 5.000." }
```

The controllers written before that alignment (`CashMovementsController`, `PurchasingController`,
`ShiftsController`, `StockAdjustmentsController`, …) still return their original envelope. Both shapes
are handled by `ApiResult<T>` on the desktop.

## 6.3 Every route

130 routes across 42 controllers. Every route carries a permission except login and health; the six
`/api/v1/*` administration controllers carry theirs at class level.

### Identity and administration (`/api/v1/...`)

| Method | Path | Permission | What it does |
| --- | --- | --- | --- |
| POST | `/auth/login` and `/api/v1/auth/login` | — | sign in, return the JWT |
| POST | `/api/v1/auth/logout` | — | revoke this session |
| GET | `/api/v1/auth/sessions` | — | this user's sessions |
| DELETE | `/api/v1/auth/sessions/{id}` | — | revoke one |
| POST | `/api/v1/auth/change-password` | — | change own password |
| GET | `/api/v1/users`, `/api/v1/users/{id}` | `users.manage` | list, read |
| POST | `/api/v1/users` | `users.manage` | create |
| PUT | `/api/v1/users/{id}` | `users.manage` | update (active flag, roles) |
| POST | `/api/v1/users/{id}/reset-password` | `users.manage` | reset |
| GET | `/api/v1/roles` | `users.manage` | roles and their permissions |
| GET | `/api/v1/audit-logs` | `audit.view` | the audit trail |
| GET | `/api/v1/settings` | `settings.manage` | all settings |
| PUT | `/api/v1/settings/{key}` | `settings.manage` | one setting |
| GET | `/api/v1/system/backup` | `settings.manage` | folder, keep count, dump list, tool presence |
| PUT | `/api/v1/system/backup/settings` | `settings.manage` | save folder and keep count |
| POST | `/api/v1/system/backup/run` | `settings.manage` | take a backup |
| GET | `/api/v1/system/backup/restore-preview` | `settings.manage` | what a restore would replace |
| POST | `/api/v1/system/backup/restore` | `settings.manage` | restore (needs `acknowledgeOverwrite`) |
| GET | `/api/v1/health`, `/health/ready`, `/health/live` | — | liveness and readiness |

`GET /api/v1/overview/summary` is the one route an `OWNER_READ_ONLY` token may call, and `OverviewController`
implements it: the branch's name, today's takings and refunds, what customers owe, the batches expiring inside
thirty days and the items at or under their minimum stock. It needs `owner.view_summary`, which only the Owner
(read-only) role holds, and it has no desktop screen on purpose: the owner reads it from elsewhere over HTTPS.
`OverviewPermissionTests` proves a token without the permission is refused and answered once the grant is written.

### Catalogue

| Method | Path | Permission | What it does |
| --- | --- | --- | --- |
| GET | `/products` | `medicines.view` | search by name, code or generic (paged) |
| GET | `/products/{id}` | `medicines.view` | one product with pricing, flags and the last price change |
| GET | `/products/{id}/units` | `medicines.view` | its selling units and conversions |
| GET | `/products/{id}/card` | `medicines.view` | the product card (stock, batches, movement) |
| GET | `/products/{id}/active-ingredients` | `medicines.view` | ingredients and strengths |
| GET | `/products/{id}/alternatives` | `medicines.view` | same-ingredient alternatives with stock |
| GET | `/products/{id}/suppliers` | `inventory.view` | which suppliers carry it |
| GET | `/products/consumption` | `medicines.view` | units sold − returned, 30 and 90 days, per day |
| POST | `/products` | `medicines.create` | create |
| PUT | `/products/{id}` | `medicines.edit` | update; a price change needs a reason and `medicines.change_price` |
| PUT | `/products/{id}/active-ingredients` | `medicines.edit` | replace the ingredient list |
| GET | `/barcodes/{code}` | `medicines.view` | resolve a scanned code (may return several items) |
| POST | `/products/import/preview` | `medicines.create` | classify a CSV without writing |
| POST | `/products/import` | `medicines.create` | write the rows |
| POST | `/labels/products` | `medicines.edit` | label data; generates and stores an internal EAN-13 when the item has none |

### Stock and inventory

| Method | Path | Permission | What it does |
| --- | --- | --- | --- |
| GET | `/batches` | `inventory.view` | batches of a product with on-hand and expiry |
| GET | `/stock-counts` | `inventory.view` | past counts, filtered by date, status or text |
| GET | `/stock-counts/{id}` | `inventory.view` | one count with its lines and differences |
| POST | `/stock-counts` | `inventory.adjust` | start a count, or a recount with `parentCountId` |
| POST | `/stock-counts/{id}/post` | `inventory.adjust` | post; a difference parks it for an approver |
| POST | `/stock-counts/{id}/approve` | `inventory.approve_adjustment` | the named approver applies it |
| POST | `/stock-adjustments` | `inventory.adjust` | adjust or destroy stock with a reason |
| POST | `/batches/{id}/recall` | `inventory.adjust` | recall a batch |
| POST | `/traceability/batches/{id}/quarantine` | `inventory.adjust` | quarantine a batch and take its stock off the shelf |
| POST | `/traceability/batches/{id}/release` | `inventory.adjust` | undo a quarantine taken by mistake |
| GET | `/storage-locations`, `/storage-locations/{id}` | `basicdata.view` | shelves |
| POST/PUT | `/storage-locations…` | `basicdata.manage` | create, edit |

### Purchasing

| Method | Path | Permission | What it does |
| --- | --- | --- | --- |
| GET | `/suppliers` | `inventory.view` | suppliers with phone, tax number, ledger balance |
| GET | `/purchase-orders`, `/purchase-orders/{id}` | `purchases.create` | orders and their lines with received quantities |
| POST | `/purchase-orders` | `purchases.create` | raise an order |
| POST | `/goods-receipts` | `purchases.receive` | book a delivery (creates batches, stock, ledger, journal) |
| GET | `/reorder-suggestions` | `purchases.create` | what to buy next |
| GET | `/supplier-returns`, `/supplier-returns/{id}` | `purchases.create` | returns with their credit |
| POST | `/supplier-returns` | `purchases.create` | return stock (a draft moves nothing) |
| POST | `/supplier-returns/{id}/post` | `purchases.create` | post a draft: stock leaves, credit recorded |
| PUT | `/supplier-returns/{id}` | `purchases.create` | edit a draft |
| DELETE | `/supplier-returns/{id}` | `purchases.create` | delete a draft |
| GET | `/supplier-balances` | `purchases.create` | bought, paid, owed |
| GET | `/supplier-payments` | `purchases.create` | payments in a date range |
| POST | `/supplier-payments` | `finance.manage_payments` | pay a supplier |
| GET | `/suppliers/{supplierId}/items` | `inventory.view` | a supplier's own item codes |
| POST | `/suppliers/{supplierId}/items` | `purchases.create` | add one |
| PUT/DELETE | `/supplier-items/{id}` | `purchases.create` | edit, remove |

### Selling

| Method | Path | Permission | What it does |
| --- | --- | --- | --- |
| POST | `/sales` | `sales.create` | post a sale and take payment |
| GET | `/sales` | `sales.view` | find sales by register or receipt number |
| GET | `/sales/{id}` | `sales.view` | one sale with lines and payments |
| POST | `/sales/{id}/returns` | `sales.refund` | return against a receipt |
| GET | `/sales-returns` | `sales.view` | returns in a date range |
| GET | `/sales-returns/{id}` | `sales.view` | one return with its lines |
| POST | `/shifts/open` | `sales.create` | open a shift |
| POST | `/shifts/{id}/close` | `sales.create` | close a shift with counted cash |
| GET | `/shifts/current` | `sales.view` | the open shift with takings, expenses, movements and live expected cash |
| POST | `/cash-movements` | `finance.manage_payments` | pay in, pay out, expense against the open shift |
| GET | `/cash-movements` | `finance.view` | movements of a shift |
| GET | `/cash-containers` | `finance.view` | drawers and safes |
| GET | `/expense-categories` | `finance.view` | active categories |
| GET | `/expenses` | `finance.view` | expenses by date and category |
| POST | `/expenses` | `finance.manage_expenses` | record an expense |
| PUT | `/expenses/{id}` | `finance.manage_expenses` | correct one (a second movement for the difference) |
| GET | `/customers`, `/customers/{id}` | `customers.view` | customers |
| POST/PUT | `/customers…` | `customers.manage` | create, update |
| GET | `/customers/receivables` | `customers.view` | who owes what |
| GET | `/customers/{id}/statement` | `customers.view` | one customer's ledger |
| POST | `/customers/{id}/payments` | `finance.manage_payments` | take a payment |
| GET | `/delivery-orders` | `sales.view` | delivery orders |
| POST | `/delivery-orders` | `sales.create` | create one for a sale |
| POST | `/delivery-orders/{id}/dispatch`, `/deliver` | `sales.create` | move it along |

### Clinical and reports

| Method | Path | Permission | What it does |
| --- | --- | --- | --- |
| GET | `/prescriptions`, `/prescriptions/{id}` | `prescriptions.view` | prescriptions with items and remaining quantities |
| POST | `/prescriptions` | `prescriptions.manage` | record one (a controlled item needs the prescriber's licence) |
| POST | `/prescriptions/{id}/validate` | `prescriptions.validate` | pre-check a cart, writes nothing |
| POST | `/prescriptions/{id}/dispense` | `prescriptions.validate` | link a sale, move dispensed quantities, write the register rows |
| GET | `/controlled-register` | `clinical.view_controlled` | the MED-014 register |
| GET | `/patients` | `prescriptions.view` | search patients (customers and prescription names) |
| GET | `/patients/{key}` | `prescriptions.view` | one patient card |
| PUT | `/patients/{key}/note` | `prescriptions.manage` | the pharmacy's note (≤ 2000 chars) |
| GET | `/reports/{name}` | `sales.view` | `sales-summary`, `stock-on-hand`, `expiry`, `profit` |
| GET | `/companies…`, `/categories…`, `/doctors…`, `/couriers…`, `/payment-accounts…` | `basicdata.view` / `basicdata.manage` | the basic-data master records |

## 6.4 How the desktop reaches it

`IApiClient` (`src/Pharmacy.Desktop.Core/Infrastructure/IApiClient.cs`) is a typed method per route.
`ApiClient` adds the bearer token from `SessionStore`, sends `X-Branch-Id` when the session has a
branch, and returns `ApiResult<T>`: either a value or an `ApiErrorBody` with the `code` and `detail`
from the problem document. Screens show `detail`; they never see an HTTP exception.

Which screens use it: the 17 "server only" screens, the product create/edit and quarantine calls, the
patient card's detail, the label data, and the fallback inside every gateway when the database does not
answer.

When the API is not running, the request fails at the socket. `ApiClient` turns that into an
`ApiResult` failure and the screen shows an empty grid or the failure panel from
`src/Pharmacy.Desktop/ScreenFailures.cs`. There is no queue and no retry: a screen that needs the server
does not work without it.

## 6.5 Deviations worth knowing

- **Two login routes.** `POST /auth/login` (unversioned, what the desktop calls) and
  `POST /api/v1/auth/login` both exist and both work.
- **Two error envelopes.** The RFC 9457 problem document with a `code` for the newer controllers; the
  older controllers' original shape for cash movements, purchasing, shifts, stock adjustments and
  supplier catalogue.
- **`docs/api-reference.md` has a broken table row**: the supplier-returns row and the batch-recall row
  are joined on one line, so the recall route appears to have no method. The route itself is correct
  (`POST /batches/{id}/recall`, `inventory.adjust`).
- **`GET /api/v1/overview/summary` does not exist** although the middleware names it (6.3).
- **Permissions are only enforced on the server.** 112 `RequirePermission` attributes cover 25 distinct
  permissions; the in-process paths check six of them. `docs/api-deletion-checklist.md` lists every
  permission with the in-process home it does or does not have, and that page is the reason the API
  cannot simply be deleted yet.
- **Refund methods differ by path**: the API accepts cash, InstaPay, wallet or credit; the in-process
  return accepts cash or credit only.
