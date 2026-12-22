# API reference
The API is an ASP.NET Core service over PostgreSQL. This page lists every route that is implemented today and marks each one against section 12 of the design document, so the gap between the spec and the code is visible in one place.
Conventions:
- Every route except `POST /auth/login` and `GET /health` needs a bearer token from login, and the server checks the permission named below. Hiding a button is not security.
- Branch-scoped routes read the branch from the token, or from the `X-Branch-Id` header when a user works in more than one branch.
- Errors are RFC 9457 problem details with a `code` extension, for example `{"type":...,"title":...,"status":409,"code":"OUT_OF_STOCK","detail":"..."}`. The older controllers that predate this alignment still return their original envelope.
- Amounts are decimal EGP values; dates are ISO 8601; identifiers are UUIDs.

## Implemented routes
| Spec section 12 request | Method | Path | Permission | Purpose | Request body | Success | Error codes |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `POST /auth/login` | POST | `/auth/login` | `-` | Sign in and receive the token | `LoginRequest` | 200 with token, user, permissions, default branch | `INVALID_REQUEST`, `NOT_ALLOWED` |
| `GET /health` | GET | `/health` | `-` | Liveness for monitoring | - | 200 when the API and database answer | - |
| `GET /batches` | GET | `/batches` | `inventory.view` | Batches with on-hand quantity and expiry for one product | - | 200 with the rows, or `{ items: [...] }` for lists | `INVALID_REQUEST` |
| `POST /cash-movements` | POST | `/cash-movements` | `finance.manage_payments` | Pay-in, pay-out or expense against the open shift | `CashMovementRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NO_OPEN_SHIFT` |
| `GET /cash-movements` | GET | `/cash-movements` | `finance.view` | Cash movements, newest first | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED` |
| `POST /goods-receipts` | POST | `/goods-receipts` | `purchases.receive` | Receive stock from a supplier invoice, creating batches | `GoodsReceiptRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /products` | GET | `/products` | `medicines.view` | Search the catalogue by name, code or generic | - | 200 with the rows, or `{ items: [...] }` for lists | `INVALID_REQUEST` |
| `GET /products/{id:guid}` | GET | `/products/{id:guid}` | `medicines.view` | One product with its pricing and flags | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_FOUND` |
| `POST /products` | POST | `/products` | `medicines.create` | Create a product | `ProductWriteRequest` | 201 with the created record, or 200 for actions | `DUPLICATE_SKU`, `INVALID_REQUEST` |
| `PUT /products/{id:guid}` | PUT | `/products/{id:guid}` | `medicines.edit` | Update a product | `ProductWriteRequest` | 200 with the updated record | `INVALID_REQUEST`, `NOT_FOUND`, `ROW_VERSION_CONFLICT` |
| `POST /purchase-orders` | POST | `/purchase-orders` | `purchases.create` | Raise a purchase order with lines | `PurchaseOrderRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /purchase-orders` | GET | `/purchase-orders?status=&supplierId=&from=&to=&page=&pageSize=` | `purchases.create` | Paged purchase orders for the branch | - | 200 `PagedResult<PurchaseOrderRow>` | `NOT_ALLOWED` |
| `GET /purchase-orders/{id}` | GET | `/purchase-orders/{id}` | `purchases.create` | One purchase order with its lines and received quantities | - | 200 `{ order, lines }` | `NOT_ALLOWED`, `NOT_FOUND` |
| `POST /traceability/batches/{id}/release` | POST | `/traceability/batches/{id}/release` | `inventory.adjust` | Undo a quarantine taken by mistake: the batch goes back on sale and the units come back | `{ reason }` | 200 with `{ id, batchNumber, status, restored, reason }` | `NOT_FOUND`, `NOT_QUARANTINED` |
| `GET /supplier-returns` | GET | `/supplier-returns?supplierId=&from=&to=&page=&pageSize=` | `purchases.create` | Paged supplier returns | - | 200 `PagedResult<SupplierReturnRow>` | `NOT_ALLOWED` |
| `GET /suppliers` | GET | `/suppliers?q=&page=&pageSize=` | `inventory.view` | Suppliers with phone, tax number and ledger balance | - | 200 `PagedResult<SupplierRow>` | `NOT_ALLOWED` |
| `POST /supplier-returns` | POST | `/supplier-returns` | `purchases.create` | Return stock to a supplier. With `draft: true` it writes a draft that moves nothing; without it the return posts at once and the stock leaves | `SupplierReturnRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `OUT_OF_STOCK` |
| `POST /supplier-returns/{id:guid}/post` | POST | `/supplier-returns/{id:guid}/post` | `purchases.create` | Post a draft supplier return: the stock leaves the shelf and the supplier credit is recorded. A posted return cannot be posted twice | - | 200 with the return | `INVALID_REQUEST`, `NOT_A_DRAFT`, `NOT_ALLOWED`, `NOT_FOUND`, `OUT_OF_STOCK` |
| `PUT /supplier-returns/{id:guid}` | PUT | `/supplier-returns/{id:guid}` | `purchases.create` | Replace a draft's reason and lines. Only a draft can be edited | `SupplierReturnDraftUpdate` | 200 with the return | `INVALID_REQUEST`, `NOT_A_DRAFT`, `NOT_ALLOWED`, `NOT_FOUND` |
| `DELETE /supplier-returns/{id:guid}` | DELETE | `/supplier-returns/{id:guid}` | `purchases.create` | Delete a draft supplier return. Only a draft can be deleted, and nothing moves | - | 200 `{ id, deleted }` | `NOT_A_DRAFT`, `NOT_ALLOWED`, `NOT_FOUND` |
| `POST /batches/{id:guid}/recall` | POST | `/batches/{id:guid}/recall` | `inventory.adjust` | Recall a batch and block it from sale | `RecallRequest` | 201 with the created record, or 200 for actions | `ALREADY_RECALLED`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /products/{id:guid}/alternatives` | GET | `/products/{id:guid}/alternatives` | `medicines.view` | Same-ingredient alternatives with stock | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /reports/{name}` | GET | `/reports/{name}` | `sales.view` | Named report: `sales-summary`, `stock-on-hand`, `expiry` (with `days`, default 90, one row per batch carrying `batchId`, `unitCost`, `status` and `daysLeft` so a row can be acted on) and `profit`, both dated reports taking `from` and `to` | - | 200 with `{ report, rows }` | `NOT_ALLOWED`, `NOT_FOUND` |
| `POST /sales` | POST | `/sales` | `sales.create` | Create a sale and take payment | `SaleRequest` | 201 with the created record, or 200 for actions | `BATCH_EXPIRED`, `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `OUT_OF_STOCK`, `PRESCRIPTION_REQUIRED`, `SHIFT_CLOSED` |
| `GET /sales` | GET | `/sales` | `sales.view` | Find sales by register or receipt number | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED` |
| `GET /sales/{id:guid}` | GET | `/sales/{id:guid}` | `sales.view` | One sale with its lines and payments | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_FOUND` |
| `POST /sales/{id:guid}/returns` | POST | `/sales/{id:guid}/returns` | `sales.refund` | Return items against a receipt | `SalesReturnRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `RETURN_EXCEEDS_SOLD` |
| `POST /shifts/open` | POST | `/shifts/open` | `sales.create` | Open a shift on a register | `OpenShiftRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NO_CASH_CONTAINER`, `NO_REGISTER`, `SHIFT_ALREADY_OPEN` |
| `POST /shifts/{id:guid}/close` | POST | `/shifts/{id:guid}/close` | `sales.create` | Close a shift and record the counted cash | `CloseShiftRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `SHIFT_ALREADY_CLOSED` |
| `GET /shifts/current` | GET | `/shifts/current` | `sales.view` | The signed-in user's open shift | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED`, `NO_OPEN_SHIFT` |
| `POST /stock-adjustments` | POST | `/stock-adjustments` | `inventory.adjust` | Adjust or destroy stock with a reason | `StockAdjustmentRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED` |
| `POST /stock-counts` | POST | `/stock-counts` | `inventory.adjust` | Start a stock count with counted quantities, or a recount of another count's variances with `parentCountId` | `StockCountRequest` | 201 with the created record, or 200 for actions | `ALREADY_RECOUNTED`, `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `PARENT_NOT_OPEN` |
| `POST /stock-counts/{id:guid}/post` | POST | `/stock-counts/{id:guid}/post` | `inventory.adjust` | Post a count: a count with any difference parks in `PENDING_APPROVAL` for the named approver and moves no stock; a count with no difference applies at once | `{ approverId }` | 201 with the created record, or 200 for actions | `APPROVER_REQUIRED`, `AWAITING_APPROVAL`, `COUNT_ALREADY_POSTED`, `NOT_ALLOWED`, `NOT_FOUND`, `SELF_APPROVAL`, `SUPERSEDED` |
| `POST /stock-counts/{id:guid}/approve` | POST | `/stock-counts/{id:guid}/approve` | `inventory.approve_adjustment` | The named approver applies a parked count's differences and closes its original as superseded | - | 200 with the count | `NOT_ALLOWED`, `NOT_FOUND`, `NOT_PENDING_APPROVAL`, `NOT_THE_APPROVER`, `SELF_APPROVAL`, `SUPERSEDED` |
| `GET /stock-counts/{id:guid}` | GET | `/stock-counts/{id:guid}` | `inventory.view` | One count with its differences | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_FOUND` |

## Added after the first alignment

| Method | Path | Permission | Purpose | Request body | Success | Error codes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/customers` | `customers.view` | List or search customers by name, code or mobile | - | 200 with `{ items, page, pageSize, totalCount }` | `NOT_ALLOWED` |
| GET | `/customers/{id}` | `customers.view` | One customer | - | 200 | `NOT_FOUND` |
| POST | `/customers` | `customers.manage` | Create a customer, generating the code when it is omitted | `CustomerWriteRequest` | 201 | `INVALID_REQUEST`, `DUPLICATE_CODE` |
| PUT | `/customers/{id}` | `customers.manage` | Update a customer, refusing a stale row version | `CustomerWriteRequest` | 200 | `INVALID_REQUEST`, `NOT_FOUND`, `ROW_VERSION_CONFLICT` |
| GET | `/products/consumption` | `medicines.view` | Units sold minus units returned in the last 30 and 90 days, per day, with the last sale date and on-hand | - | 200 with `{ items, definition }` | `NOT_ALLOWED` |
| GET | `/prescriptions` | `prescriptions.view` | List or search prescriptions by number, patient, prescriber or customer, optionally by status | - | 200 with `{ items, page, pageSize, totalCount }` | `NOT_ALLOWED` |
| GET | `/prescriptions/{id}` | `prescriptions.view` | One prescription with its items, dispensed quantities and on-hand | - | 200 with `{ header, items }` | `NOT_FOUND` |
| POST | `/prescriptions` | `prescriptions.manage` | Record a prescription against a customer and its items, issuing the prescription number | `PrescriptionWriteRequest` | 201 with `{ header, items }` | `INVALID_REQUEST`, `NOT_FOUND` |
| POST | `/prescriptions/{id}/validate` | `prescriptions.validate` | Pre-check a cart against a prescription without writing anything | `{ lines: [{ medicineId, quantity }] }` | 200 with `{ ok, items[] }` | `INVALID_REQUEST`, `NOT_FOUND`, `PRESCRIPTION_MISMATCH`, `OVER_DISPENSED`, `PRESCRIPTION_EXPIRED`, `PRESCRIPTION_REJECTED`, `PRESCRIPTION_EXHAUSTED` |
| POST | `/prescriptions/{id}/dispense` | `prescriptions.validate` | Dispense a receipt against a prescription: link the sale, move the dispensed quantities, write the controlled register entries. Idempotent on the sale | `{ saleId }` | 200 with `{ header, items }` | `NOT_FOUND`, `PRESCRIPTION_MISMATCH`, `OVER_DISPENSED`, `PRESCRIPTION_EXPIRED`, `PRESCRIPTION_REJECTED`, `PRESCRIPTION_EXHAUSTED` |
| GET | `/controlled-register` | `clinical.view_controlled` | The append-only MED-014 register, filterable by text and date range | - | 200 with `{ items, page, pageSize, totalCount }` | `NOT_ALLOWED` |

## Traceability: batch quarantine

| Method | Path | Permission | Purpose | Request body | Success | Error codes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/traceability/batches/{id}/quarantine` | `inventory.adjust` | Block a batch the authority will not accept: quarantine the batch and its serials, take its stock off the shelf | `{ reason }` | 200 with `{ id, batchNumber, status, quarantined, reason }` | `NOT_FOUND`, `BATCH_BLOCKED` |

`GET /reports/stock-on-hand` answers one row per active medicine with `sku`, `nameAr`, `nameEn`, `onHand`,
`available`, `quarantined`, `expired` and `minimumStock`, plus a `definition` string. `onHand` is every unit on
the shelf whatever state its batch is in; `available` is what can be sold, meaning active batches that are not
expired less what is reserved; `quarantined` covers quarantined and recalled batches; `expired` is batches past
their expiry date. Quarantined and expired units are also part of `onHand`, so the columns are not additive.
`GET /reports/expiry` takes `days` (default 90) and lists the batches that run out inside that window.

A stock count records the person who counted it (`counted_by`) when it is created, and posting names the
approver in `{ "approverId": "..." }`. The approver has to be an active user other than the counter; the
schema's `CHECK (approved_by <> counted_by)` is what that enforces. A count posted without an approver by the
person who counted it answers 409 `APPROVER_REQUIRED`, and naming the counter answers 409 `SELF_APPROVAL`.

Consumption is computed from the sale lines and the posted returns every time it is read. It is defined as units sold in the window, minus units returned against those sales in the same window, divided by the days in the window, so returns reduce consumption and no cached counter can drift.

## Coverage against section 12

Every request listed in section 12 of the design document now has a route: login, product search, alternatives, product create and update, batch stock, goods receipts, sales create and lookup, sales returns, shift open and close, cash movements, stock adjustments, stock counts and posting, purchase orders, supplier returns, batch recall, reports, batch quarantine and health.

## Deliberate deviations from the spec

These are the places where the implementation knowingly differs from the document. Everything else follows section 12.

| Area | Spec says | We do | Why |
| --- | --- | --- | --- |
| Identifiers | Integer keys in the example payloads | UUID keys everywhere | The shipped schema (`database/02_Database_Schema_PostgreSQL.sql`) uses UUID primary keys on all 89 tables. Changing the key type is a destructive migration and is waiting on the owner's decision. |
| Sale request `shiftId` | `12` (an integer) | A shift UUID | Same reason as above: `cash_sessions.id` is a UUID. |
| Payment method | `"cash"` | `"CASH"`, `"INSTAPAY"`, `"WALLET"`, `"CREDIT"` in upper case | The column is upper case throughout the database and reports compare against it. The API accepts either case, stores the upper-case form, and refuses anything else with 400 `INVALID_TENDER`. Cash, InstaPay and wallet are label-only tenders that post like cash; credit writes a customer receivable. Visa and card are not tenders this till accepts. |
| Errors from the pre-existing controllers | One RFC 9457 format everywhere | The routes in this reference return RFC 9457 with a `code` extension; the older controllers (users, roles, settings, audit logs, auth) still return their original envelope | Those controllers belong to the previous phase and are unchanged so nothing already working breaks. They are scheduled for the same format. |
| Shift expected cash | Not specified | Opening float plus cash sales, plus pay-ins, minus pay-outs and expenses | The cash movements belong to the shift, so a drawer that is short because of an expense must not look short by that amount. The screen and the close response use this figure. |
| Rounding | Not specified | Sale line totals round half away from zero at two decimals, and the sale total is the sum of the lines | Matches what the cash drawer expects and what the reconciliation query checks. |
| Sale screen fields with no model behind them | The reference layout has Box and Supplier on the sale header, and Package and Kobon buttons | Box shows the register's cash drawer name; Supplier, Package and Kobon are gone | A sale has no supplier, no coupon and no pack concept in this schema, and the unit is the base unit. A disabled button where the hand lands is worse than no button: the till commits with one control, Pay (F9). |
| Line discounts | The reference layout has Dis % and Dis Value per line | The columns are shown and read as zero, and the invoice-level discount is display only until the API accepts it | POST /sales has no discount field yet; the next slice adds it so the discount changes the total the server stores, not just the screen. |
| Prescriptions | A sale can reference a prescription | `prescriptionId` is accepted and required for prescription-only products and for every controlled medicine; the prescription screen exists and dispenses a receipt against a prescription | The register is written by the dispense call, not by the sale, so a controlled sale without a prescription is refused at the sale and the register entry is never missing. |
| Patient national ID in the register | The register records the patient's national ID | The column exists (`patient_national_id_encrypted`) and stays empty until a screen collects it with PDPL consent | Collecting an encrypted national ID needs the consent flow, which is not built. |
| The 46 tables the spec does not model | The spec models a subset of the schema | The extra tables stay in place as extensions | Deleting them is a destructive change and is waiting on the owner's decision. |

### Purchasing response fields

`PagedResult<T>`: `items`, `page`, `pageSize`, `totalCount`, `totalPages`.

`PurchaseOrderRow`: `id`, `number`, `supplierId`, `supplierName`, `orderDate`, `status`, `total`, `receivedTotal`
(`receivedTotal` is the value of posted receipts, `total` the ordered value).

`GET /purchase-orders/{id}` returns `order` (`id`, `number`, `supplierId`, `supplierName`, `orderDate`,
`expectedDate`, `status`, `notes`, `total`) and `lines[]` (`lineId`, `productId`, `productName`, `unitId`,
`quantity`, `unitCost`, `receivedQuantity`, `remainingQuantity`).

Receiving is a goods receipt: `POST /goods-receipts` with `purchaseOrderNumber` is the only receive path,
and it refuses an over-receipt with 409 `OVER_RECEIPT`.

`SupplierReturnRow`: `id`, `number`, `returnType`, `supplierId`, `supplierName`, `returnDate`, `status`, `totalCredit`.

`SupplierRow`: `id`, `supplierCode`, `name`, `phone`, `taxRegNo`, `openingBalance`, `balance`
(`balance` = opening balance + ledger credits - ledger debits).

`POST /goods-receipts` accepts `purchaseOrderNumber`; the receipt is linked to that order and the order's
status is recomputed from received quantities inside the same transaction, so the response carries
`purchaseOrderId` and `purchaseOrderStatus` (`PARTIALLY_RECEIVED` or `RECEIVED`).

## Basic data

Six master resources, each with a list, a get, a create and an update. Reads need `basicdata.view`, writes
need `basicdata.manage`. A record is deactivated by sending `isActive: false` to its update route, never
deleted. Updates accept the `rowVersion` they were loaded with and answer `409 ROW_VERSION_CONFLICT` when
the record moved; a name or code that is already used answers `409 DUPLICATE_NAME` or `409 DUPLICATE_CODE`.

| Route | Notes |
| --- | --- |
| `GET /companies?q=&page=&pageSize=` | `name`, `nameAr`, `country`, `isActive`, `rowVersion`, `productCount` (the active products of the company). |
| `GET /companies/{id}` | One company, same shape. |
| `GET /companies/{id}/products` | The products that belong to the company: `sku`, `nameEn`, `nameAr`, `isActive`, `sellingPrice`. |
| `POST /companies`, `PUT /companies/{id}` | `name` (required, unique), `nameAr`, `country`, `isActive`. |
| `GET /categories?q=` | `nameEn`, `nameAr`, `parentId`, `parentName`, `isActive`, `rowVersion`, `productCount`. |
| `POST /categories`, `PUT /categories/{id}` | `nameEn` (required, unique under its parent), `nameAr`, `parentId` (must exist and cannot be the category itself). |
| `GET /storage-locations?q=` | Branch scoped: `locationCode`, `zone`, `cabinet`, `shelf`, `bin`, `description`, `isActive`, `rowVersion`, `productCount`. |
| `POST /storage-locations`, `PUT /storage-locations/{id}` | `locationCode` (required, unique in the branch) plus the shelf fields. |
| `GET /doctors?q=` | Branch scoped: `fullName`, `clinic`, `phone`, `license`, `isActive`, `rowVersion`, `prescriptionCount`. This is the list a prescription's doctor picker reads, so it carries the licence and the active flag. |
| `GET /doctors/{id}/prescriptions` | The prescriptions written by the doctor: number, patient, issue date, status. Matched on `doctor_id`, or on the prescriber name for prescriptions recorded before the link existed. |
| `POST /doctors`, `PUT /doctors/{id}` | `fullName` (required), `clinic`, `phone`, `license`, `isActive`, `rowVersion`. |
| `GET /couriers?q=` | Branch scoped: `fullName`, `phone`, `isActive`, `rowVersion`, `deliveryCount`. |
| `POST /couriers`, `PUT /couriers/{id}` | `fullName` and `phone` required, `isActive`, `rowVersion`. |
| `GET /payment-accounts?q=&kind=` | Branch scoped: `name`, `kind` (`BANK` or `WALLET`), `accountNumber`, `holderName`, `isActive`, `rowVersion`. |
| `POST /payment-accounts`, `PUT /payment-accounts/{id}` | `name` (required, unique in the branch), `kind` (must be `BANK` or `WALLET`), `accountNumber`, `holderName`, `isActive`. |

The courier list used to live in `DeliveryOrdersController`; it now belongs to `CouriersController`, which
also owns the create and update routes.
