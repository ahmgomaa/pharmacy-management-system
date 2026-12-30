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
| `GET /registers` | GET | `/registers` | `settings.manage` | The registers of the branch, each with the drawer its shift opens against and who has it open | - | 200 `{ items, totalCount }` | `NOT_ALLOWED` |
| `POST /registers` | POST | `/registers` | `settings.manage` | Add a register and the cash drawer that belongs to it, in one transaction | `RegisterWriteRequest` | 201 with the register | `DUPLICATE_REGISTER`, `INVALID_REQUEST`, `NOT_ALLOWED` |
| `PUT /registers/{id:guid}` | PUT | `/registers/{id:guid}` | `settings.manage` | Rename a register or turn it on or off. The code does not change, and a register with an open shift cannot be turned off | `RegisterUpdateRequest` | 200 with the register | `DUPLICATE_REGISTER`, `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `REGISTER_IN_SHIFT`, `ROW_VERSION_CONFLICT` |
| `GET /batches` | GET | `/batches` | `inventory.view` | Batches with on-hand quantity and expiry for one product | - | 200 with the rows, or `{ items: [...] }` for lists | `INVALID_REQUEST` |
| `POST /cash-movements` | POST | `/cash-movements` | `finance.manage_payments` | Pay-in, pay-out or expense against the open shift, with a reason and the person who moved it | `CashMovementRequest` | 200 with the created record | `INVALID_REQUEST`, `NOT_ALLOWED`, `NO_OPEN_SHIFT` |
| `GET /cash-movements` | GET | `/cash-movements?shiftId=` | `finance.view` | Cash movements, newest first, each with its kind, the drawer it moved and the person who moved it | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED` |
| `POST /goods-receipts` | POST | `/goods-receipts` | `purchases.receive` | Receive stock from a supplier invoice, creating batches | `GoodsReceiptRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /products` | GET | `/products` | `medicines.view` | Search the catalogue by name, code or generic | - | 200 with the rows, or `{ items: [...] }` for lists | `INVALID_REQUEST` |
| `GET /products/{id:guid}` | GET | `/products/{id:guid}` | `medicines.view` | One product with its pricing and flags | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_FOUND` |
| `POST /products` | POST | `/products` | `medicines.create` | Create a product | `ProductWriteRequest` | 201 with the created record, or 200 for actions | `DUPLICATE_SKU`, `INVALID_REQUEST` |
| `PUT /products/{id:guid}` | PUT | `/products/{id:guid}` | `medicines.edit` | Update a product; a price change needs a reason and `medicines.change_price` | `ProductWriteRequest` | 200 with the updated record | `INVALID_REQUEST`, `NOT_FOUND`, `PRICE_PERMISSION_REQUIRED`, `PRICE_REASON_REQUIRED`, `ROW_VERSION_CONFLICT` |
| `POST /purchase-orders` | POST | `/purchase-orders` | `purchases.create` | Raise a purchase order with lines | `PurchaseOrderRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /reorder-suggestions` | GET | `/reorder-suggestions?q=&page=&pageSize=` | `purchases.create` | What to buy next: items whose sellable stock is under their minimum stock, with the sales rate, pack size and last cost and supplier | - | 200 with the rows, `page`, `pageSize`, `totalCount` and a `definition` string | `NOT_ALLOWED` |
| `GET /purchase-orders` | GET | `/purchase-orders?status=&supplierId=&from=&to=&page=&pageSize=` | `purchases.create` | Paged purchase orders for the branch | - | 200 `PagedResult<PurchaseOrderRow>` | `NOT_ALLOWED` |
| `GET /purchase-orders/{id}` | GET | `/purchase-orders/{id}` | `purchases.create` | One purchase order with its lines and received quantities | - | 200 `{ order, lines }` | `NOT_ALLOWED`, `NOT_FOUND` |
| `POST /traceability/batches/{id}/release` | POST | `/traceability/batches/{id}/release` | `inventory.adjust` | Undo a quarantine taken by mistake: the batch goes back on sale and the units come back | `{ reason }` | 200 with `{ id, batchNumber, status, restored, reason }` | `NOT_FOUND`, `NOT_QUARANTINED` |
| `GET /supplier-returns` | GET | `/supplier-returns?supplierId=&from=&to=&page=&pageSize=` | `purchases.create` | Paged supplier returns | - | 200 `PagedResult<SupplierReturnRow>` | `NOT_ALLOWED` |
| `GET /suppliers` | GET | `/suppliers?q=&page=&pageSize=` | `inventory.view` | Suppliers with phone, tax number and ledger balance | - | 200 `PagedResult<SupplierRow>` | `NOT_ALLOWED` |
| `POST /supplier-returns` | POST | `/supplier-returns` | `purchases.create` | Return stock to a supplier. With `draft: true` it writes a draft that moves nothing; without it the return posts at once and the stock leaves | `SupplierReturnRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `OUT_OF_STOCK` |
| `POST /supplier-returns/{id:guid}/post` | POST | `/supplier-returns/{id:guid}/post` | `purchases.create` | Post a draft supplier return: the stock leaves the shelf and the supplier credit is recorded. A posted return cannot be posted twice | - | 200 with the return | `INVALID_REQUEST`, `NOT_A_DRAFT`, `NOT_ALLOWED`, `NOT_FOUND`, `OUT_OF_STOCK` |
| `PUT /supplier-returns/{id:guid}` | PUT | `/supplier-returns/{id:guid}` | `purchases.create` | Replace a draft's reason and lines. Only a draft can be edited | `SupplierReturnDraftUpdate` | 200 with the return | `INVALID_REQUEST`, `NOT_A_DRAFT`, `NOT_ALLOWED`, `NOT_FOUND` |
| `DELETE /supplier-returns/{id:guid}` | DELETE | `/supplier-returns/{id:guid}` | `purchases.create` | Delete a draft supplier return. Only a draft can be deleted, and nothing moves | - | 200 `{ id, deleted }` | `NOT_A_DRAFT`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /supplier-balances` | GET | `/supplier-balances?q=&page=&pageSize=` | `purchases.create` | Every supplier with what was bought on posted receipts, what has been paid and what is still owed | - | 200 `{ items, page, pageSize, totalCount }` | `NOT_ALLOWED` |
| `GET /supplier-payments` | GET | `/supplier-payments?supplierId=&from=&to=&pageSize=` | `purchases.create` | Payments made to suppliers, newest first, with the reference, the drawer and who recorded them | - | 200 `{ items, from, to }` | `NOT_ALLOWED` |
| `POST /supplier-payments` | POST | `/supplier-payments` | `finance.manage_payments` | Pay a supplier from the drawer or a safe, InstaPay or a wallet. Cash needs an open shift, posts a `SUPPLIER_PAYMENT` cash movement and a credit on the supplier ledger | `SupplierPaymentWrite` | 200 `{ payment, balance }` | `INVALID_REQUEST`, `INVALID_TENDER`, `NO_OPEN_SHIFT`, `NOT_ALLOWED`, `NOT_FOUND` |
| `POST /supplier-returns` | POST | `/supplier-returns` | `purchases.create` | Return stock to a supplier | `SupplierReturnRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `OUT_OF_STOCK` || `POST /batches/{id:guid}/recall` | POST | `/batches/{id:guid}/recall` | `inventory.adjust` | Recall a batch and block it from sale | `RecallRequest` | 201 with the created record, or 200 for actions | `ALREADY_RECALLED`, `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /products/{id:guid}/alternatives` | GET | `/products/{id:guid}/alternatives` | `medicines.view` | Same-ingredient alternatives with stock | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /reports/{name}` | GET | `/reports/{name}` | `sales.view` | Named report: `sales-summary`, `stock-on-hand`, `expiry` (with `days`, default 90, one row per batch carrying `batchId`, `unitCost`, `status` and `daysLeft` so a row can be acted on) and `profit`, both dated reports taking `from` and `to` | - | 200 with `{ report, rows }` | `NOT_ALLOWED`, `NOT_FOUND` |
| `POST /sales` | POST | `/sales` | `sales.create` | Create a sale and take payment | `SaleRequest` | 201 with the created record, or 200 for actions | `BATCH_EXPIRED`, `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `OUT_OF_STOCK`, `PRESCRIPTION_REQUIRED`, `SHIFT_CLOSED`, and the dispense's own refusals (`OVER_DISPENSED`, `PRESCRIPTION_MISMATCH`, `PRESCRIPTION_EXPIRED`, `PRESCRIPTION_REJECTED`, `PRESCRIPTION_EXHAUSTED`) when the sale carries a prescription: the dispense is written in the sale's transaction |
| `GET /sales` | GET | `/sales` | `sales.view` | Find sales by register or receipt number | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED` |
| `GET /sales/{id:guid}` | GET | `/sales/{id:guid}` | `sales.view` | One sale with its lines and payments | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_FOUND` |
| `POST /sales/{id:guid}/returns` | POST | `/sales/{id:guid}/returns` | `sales.refund` | Return items against a receipt and record the refund method (`refundMethod`: cash, InstaPay, wallet or credit; default cash) | `SalesReturnRequest` | 200 with the return, its total and its refund method | `INVALID_REQUEST`, `INVALID_TENDER`, `NOT_ALLOWED`, `NOT_FOUND`, `RETURN_EXCEEDS_SOLD` |
| `GET /sales-returns` | GET | `/sales-returns?from=&to=&invoiceNumber=&page=&pageSize=` | `sales.view` | Sales returns in a date range, newest first, with the original invoice, the item count, the reason, the refund method and the total | - | 200 `{ items, page, pageSize, totalCount, from, to }` | `NOT_ALLOWED` |
| `GET /sales-returns/{id:guid}` | GET | `/sales-returns/{id:guid}` | `sales.view` | One return with the items that went back, their quantities, refunds and restock flags | - | 200 with the return and `lines` | `NOT_ALLOWED`, `NOT_FOUND` |
| `GET /expense-categories` | GET | `/expense-categories` | `finance.view` | The active expense categories | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED` |
| `GET /expenses` | GET | `/expenses?from=&to=&categoryId=&page=&pageSize=` | `finance.view` | Expenses in a date range, by category, with the drawer or safe each one left | - | 200 `{ items, page, pageSize, totalCount, from, to }` | `NOT_ALLOWED` |
| `POST /expenses` | POST | `/expenses` | `finance.manage_expenses` | Record an expense paid in cash, InstaPay or wallet; a cash expense posts an `EXPENSE` movement against the open shift's drawer | `ExpenseWrite` | 200 with the stored expense | `INVALID_REQUEST`, `INVALID_TENDER`, `NOT_ALLOWED`, `NOT_FOUND` |
| `PUT /expenses/{id:guid}` | PUT | `/expenses/{id:guid}` | `finance.manage_expenses` | Correct an expense; the drawer is corrected by a new movement for the difference, never by editing the ledger | `ExpenseWrite` (with `rowVersion`) | 200 with the stored expense | `INVALID_REQUEST`, `INVALID_TENDER`, `NOT_ALLOWED`, `NOT_FOUND`, `STALE_ROW` |
| `GET /cash-containers` | GET | `/cash-containers` | `finance.view` | The branch's drawers and safes, drawers first | - | 200 with the rows, or `{ items: [...] }` for lists | `NOT_ALLOWED` |
| `POST /shifts/open` | POST | `/shifts/open` | `sales.create` | Open a shift on a register | `OpenShiftRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NO_CASH_CONTAINER`, `NO_REGISTER`, `SHIFT_ALREADY_OPEN` |
| `POST /shifts/{id:guid}/close` | POST | `/shifts/{id:guid}/close` | `sales.create` | Close a shift and record the counted cash | `CloseShiftRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `SHIFT_ALREADY_CLOSED` |
| `GET /shifts/current` | GET | `/shifts/current` | `sales.view` | The signed-in user's open shift with its takings by tender, its expenses, its cash movements, the live expected cash and who opened it | - | 200 with the shift | `NOT_ALLOWED`, `NO_OPEN_SHIFT` |
| `POST /stock-adjustments` | POST | `/stock-adjustments` | `inventory.adjust` | Adjust or destroy stock with a reason | `StockAdjustmentRequest` | 201 with the created record, or 200 for actions | `INVALID_REQUEST`, `NOT_ALLOWED` |
| `GET /stock-counts` | GET | `/stock-counts?from=&to=&status=&scope=&page=&pageSize=` | `inventory.view` | Past counts, newest first, narrowed by a date range, a status, or a word matched against the scope and the count number. Each row carries lines, variances, net difference, who counted it, who approved it and the count it recounts | - | 200 `PagedResult<StockCountRow>` | `INVALID_REQUEST`, `NOT_ALLOWED` |
| `POST /stock-counts` | POST | `/stock-counts` | `inventory.adjust` | Start a stock count with counted quantities, or a recount of another count's variances with `parentCountId`. A line may carry an optional `reason` of up to 300 characters saying why it moved; a missing reason never blocks the count | `StockCountRequest` | 201 with the created record, or 200 for actions | `ALREADY_RECOUNTED`, `INVALID_REQUEST`, `NOT_ALLOWED`, `NOT_FOUND`, `PARENT_NOT_OPEN` |
| `GET /stock-counts/{id:guid}` | GET | `/stock-counts/{id:guid}` | `inventory.view` | One count with its lines, each carrying sku, names, batch number, expiry, the snapshot quantity, the counted quantity, the difference and the optional reason | - | 200 with the count | `NOT_ALLOWED`, `NOT_FOUND` |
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
| POST | `/prescriptions` | `prescriptions.manage` | Record a prescription against a customer and its items, issuing the prescription number. Each item carries `dose`, `frequency` and `duration` beside its quantity and instructions. The refill count is 0 to 99, and a prescription that carries a controlled medicine needs the prescriber's licence, because the register row records it | `PrescriptionWriteRequest` | 201 with `{ header, items }` | `INVALID_REQUEST`, `NOT_FOUND` |
| POST | `/prescriptions/{id}/validate` | `prescriptions.validate` | Pre-check a cart against a prescription without writing anything | `{ lines: [{ medicineId, quantity }] }` | 200 with `{ ok, items[] }` | `INVALID_REQUEST`, `NOT_FOUND`, `PRESCRIPTION_MISMATCH`, `OVER_DISPENSED`, `PRESCRIPTION_EXPIRED`, `PRESCRIPTION_REJECTED`, `PRESCRIPTION_EXHAUSTED` |
| POST | `/prescriptions/{id}/dispense` | `prescriptions.validate` | Dispense a receipt against a prescription: link the sale, move the dispensed quantities, write the controlled register entries. Idempotent on the sale | `{ saleId }` | 200 with `{ header, items }` | `NOT_FOUND`, `PRESCRIPTION_MISMATCH`, `OVER_DISPENSED`, `PRESCRIPTION_EXPIRED`, `PRESCRIPTION_REJECTED`, `PRESCRIPTION_EXHAUSTED` |
| GET | `/patients` | `prescriptions.view` | Search patients by name, mobile or code: every customer plus the patient names written on prescriptions. The key is `customer:<id>` for a customer and `name:<name>` for a patient with no customer record | - | 200 with `{ items, totalCount }` | `NOT_ALLOWED` |
| GET | `/patients/{key}` | `prescriptions.view` | One patient's card: the details, the prescriptions with their dates and doctors, the dispensed lines with quantities, the controlled register entries against those prescriptions, and the note the pharmacy keeps | - | 200 with `{ patient, prescriptions, dispensed, controlled }` | `NOT_FOUND` |
| PUT | `/patients/{key}/note` | `prescriptions.manage` | Save the note the pharmacy keeps on a patient, at most 2000 characters; an empty note clears it | `PatientNoteRequest` | 200 with `{ patientKey, note }` | `INVALID_REQUEST`, `NOT_FOUND` |
| GET | `/controlled-register` | `clinical.view_controlled` | The append-only MED-014 register, filterable by text and date range | - | 200 with `{ items, page, pageSize, totalCount }` | `NOT_ALLOWED` |
| GET | `/barcodes/{code}` | `medicines.view` | Resolve a barcode to its item, so a scanned label finds the same product its code does | - | 200 with the product row and its `barcode` | `INVALID_REQUEST`, `NOT_FOUND` |
| POST | `/labels/products` | `medicines.edit` | What goes on each item's label. An item with no barcode gets an internal EAN-13 generated here and stored on the item, so the next call returns the same code | `{ productIds: [uuid] }` | 200 with `{ items: [{ productId, sku, nameEn, nameAr, sellingPrice, barcode, barcodeType, isNew }] }` | `INVALID_REQUEST`, `NOT_FOUND` |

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

Changing a product's `sellingPrice` on `PUT /products/{id}` needs `priceChangeReason` and the
`medicines.change_price` permission. Without the reason the route answers 400 `PRICE_REASON_REQUIRED`; without
the permission, 403 `PRICE_PERMISSION_REQUIRED`. The change is written to `medicine_price_history` with the old
price, the new price, the user and the reason. A save that does not move the price needs neither.
`GET /products/{id}` returns the newest history row alongside the product as `lastPrice`, `previousPrice`,
`lastPriceReason` and `lastPriceChangedAt` (all null when the price never changed), so a client can show the last
change without a second call.

A product carries a default shelf as `defaultLocationCode` on `GET /products`, `GET /products/{id}`,
`POST /products` and `PUT /products/{id}`. It is written to `medicines.default_location_id`; a code that has never
been used is created as a `storage_locations` row for the user's branch, the same rule the goods receipt route
applies to a line's `locationCode`. The desktop receiving screen prefills each line from it and the receiver can
still override the shelf per line, so one delivery can be put away on several shelves.
A stock count records the person who counted it (`counted_by`) when it is created, and posting names the
approver in `{ "approverId": "..." }`. The approver has to be an active user other than the counter; the
schema's `CHECK (approved_by <> counted_by)` is what that enforces. A count with any difference posted without an
approver answers 409 `APPROVER_REQUIRED` whoever posts it, and naming the counter answers 409 `SELF_APPROVAL`. A
count with no difference needs no approver: it moves no stock and applies at once.

`GET /reorder-suggestions` suggests an item when its available stock is under its minimum stock. Available counts
active, unexpired batches less what is reserved; the sales rate is units sold minus units returned over the window
divided by its days; the last cost and supplier come from the most recent posted goods receipt's effective unit
cost (the cost spread over any bonus units), or from the newest batch when nothing was received yet. The desktop
turns a supplier's group into a purchase order, and the quantities it proposes are a proposal only: the buyer
edits them and the order is raised through the normal purchase-order route.

Consumption is computed from the sale lines and the posted returns every time it is read. It is defined as units sold in the window, minus units returned against those sales in the same window, divided by the days in the window, so returns reduce consumption and no cached counter can drift.

## Coverage against section 12

The register routes are the one addition beyond section 12: the document puts counters on the Admin screen (section 11) and models the till as `pos_terminal` (section 13), but lists no route for them, the way it lists none for users or settings.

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
| Prescriptions | A sale can reference a prescription | `prescriptionId` is accepted and required for prescription-only products and for every controlled medicine; the prescription screen exists and dispenses a receipt against a prescription | The register is written by the dispense, and a sale that carries a prescription dispenses inside the sale's own transaction: a controlled sale without a prescription is refused at the sale, and a sale whose dispense is refused is rolled back, so an invoice cannot exist without its MED-014 line. |
| Patient national ID in the register | The register records the patient's national ID | The column exists (`patient_national_id_encrypted`) and stays empty until a screen collects it with PDPL consent | Collecting an encrypted national ID needs the consent flow, which is not built. |
| Seeded System Administrator permissions | The administrator was seeded with `medicines.view` only | `medicines.create`, `medicines.edit` and `medicines.change_price` are added | A single-owner pharmacy has one person who is both owner and administrator, and that person maintains the catalogue. The price rule is unchanged: a price change still needs a reason (`PRICE_REASON_REQUIRED`) and is still written to `medicine_price_history`. Nothing else was widened. |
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

## Importing items from the owner's file

The desktop imports in process and no longer calls these two routes: `LocalItemImportGateway` runs the same
classifier and the same writer, so the screen and these endpoints cannot disagree about a row. The routes stay
for a caller that runs the API.

`POST /products/import/preview` takes the file as `file` and answers `totalRows`, `counts` per status
(`ADD`, `DUPLICATE`, `CONFLICT`, `ERROR`), up to two hundred `samples` with the row number, status, name,
company, barcode and reason, and the list of shared barcodes as `conflicts`. Nothing is written.

`POST /products/import` writes one slice: `from` (zero-based row offset) and `count` (1 to 2000) select the
rows, so a 38,000 row file is imported in batches and an interrupted run resumes at `next` instead of
starting again. It answers `processed`, `next`, `hasMore`, `added`, `skipped`, `failed` and up to two
hundred `failures` with the row number and the reason.

`product_id` in the file is the item's own code and is stored as the product's `sku` unchanged: it is what
the label prints, so the import never rewrites or renumbers it. `primary_barcode` is the international
barcode, kept on the item so a supplier scan still finds it.

A barcode that appears on more than one row is not what identifies an item, so it never holds a row back
and is never stripped. `barcodePolicy` defaults to `STORE`: every such row is imported with its barcode as
it comes, and the preview still counts those rows and lists the barcodes as `conflicts` so the owner can
see them. `REFUSE` (hold those rows and report them as `CONFLICT`) and `FLAG` (import them without the
barcode) stay in the API for a caller that wants them; the desktop import screen offers neither and always
sends `STORE`.

Rows with no name, no `product_id` or no price are `ERROR` with the reason, never defaulted. Companies,
categories and routes are matched case-insensitively and created when missing; a route the catalogue does
not know is stored as no route rather than invented.

### Units and pack sizes the import writes

Every imported item gets a base unit, `Piece` with conversion 1, because the till prices a line through
`medicine_units` and an item without a unit row cannot be sold. When the row itself states how many
pieces are in a pack, a `Box` unit carries that conversion: the leading integer in `pack_size` when it
names pieces ("20 tabs", "14 caps"), otherwise a count in the product name when `pack_size` is empty.
A volume or a strength is not a count, and the `units` column is never used - it is not pieces per pack.

Both responses answer `withPackSize` and `needsPackSize` for the rows that were (or would be) added, and
`needsSamples` lists the rows nothing in the file gives a pack size for, with their form. Single
containers - syrups, creams, sprays, vials, drops - are one sellable unit and are not listed. Nothing is
guessed: `units_per_pack` is the count the row states, or null.
