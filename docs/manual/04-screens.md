# 4. Every screen

*Describes commit `486a7a8`.*

## 4.1 The shell

One window, `src/Pharmacy.Desktop/ShellWindow.xaml`, holds everything: a classic drop-down menu bar on
top, a status band under it, the current screen in the middle, a status bar at the bottom. The menu is
a table in `ShellViewModel.MenuDefinition`, and the language toggle sits at the right of the status
band (it reads **English** when the program is in English and **العربية** when it is in Arabic). The
status band carries the pharmacy name, branch, register, version, working date, clock, signed-in user,
shift, and connection state.

Every screen fills the same four regions (`Views/Controls/ScreenLayout.cs`): a header with the
document's fields, a grid, a totals strip, and an action row of buttons each labelled with its key.

Keys, where a screen uses them: **F2** search, **F3** new/customer, **F4** edit/discount, **F5**
refresh, **F6** deactivate/alternatives, **F7** prescription, **F8** hold, **F9** the primary action,
**Esc** cancel or clear a line, **Enter** on the code column looks the item up and drops to the next row.

### Screen states used below

| State | Meaning |
| --- | --- |
| **In-process** | Reads and writes PostgreSQL from inside the program. Works on an installed machine with no server. |
| **Server only** | Calls the ASP.NET Core API. On an installed machine (no API) it shows an empty grid or a failure panel. |
| **Mixed** | Reads in-process, writes through the API, or the reverse. |
| **Placeholder** | Opens an empty screen. |

### The menu, exactly as it is

Twelve drop-downs and **thirty entries**. Every screen is registered in
`src/Pharmacy.Desktop/ModuleRegistry.cs`; a screen registered but not in the menu cannot be opened.

| # | Menu | Entry | Screen id | State |
| --- | --- | --- | --- | --- |
| 1 | Sales | Point of sale | `sales.pos` | In-process |
| 2 | Sales | Returns | `sales.returns` | In-process |
| 3 | Sales | Returns list | `sales.returnsList` | Server only |
| 4 | Sales | Shift | `sales.shift` | In-process |
| 5 | Purchases | Goods receiving | `purchases.receiving` | In-process |
| 6 | Purchases | Orders and suppliers | `purchases.orders` | In-process |
| 7 | Purchases | Supplier payments | `purchases.supplierPayments` | Server only |
| 8 | Inventory | Products and batches | `catalog.medicines` | Mixed |
| 9 | Inventory | Import items from a file | `catalog.import` | In-process |
| 10 | Inventory | Stock count | `inventory.count` | In-process |
| 11 | Inventory | Expiry management | `inventory.expiry` | In-process |
| 12 | Prescriptions | Prescriptions and register | `clinical.prescriptions` | Server only |
| 13 | Shortages | Shortages | `inventory.shortages` | Placeholder |
| 14 | Customers | Customers | `customers.master` | Server only |
| 15 | Customers | Receivables | `customers.receivables` | Server only |
| 16 | Customers | Delivery | `delivery.orders` | Server only |
| 17 | Suppliers | Suppliers | `suppliers.master` | Placeholder |
| 18 | Finance | Cash movements | `finance.cash` | In-process |
| 19 | Finance | Expenses | `finance.expenses` | Server only |
| 20 | Reports | Dashboard | `dashboard.home` | Server only |
| 21 | Reports | Reports | `reports.center` | Server only |
| 22 | Basic data | Companies | `basicdata.companies` | Server only |
| 23 | Basic data | Categories | `basicdata.categories` | Server only |
| 24 | Basic data | Shelves and locations | `basicdata.locations` | Server only |
| 25 | Basic data | Doctors | `basicdata.doctors` | Server only |
| 26 | Basic data | Couriers | `basicdata.couriers` | Server only |
| 27 | Basic data | Banks and wallets | `basicdata.accounts` | Server only |
| 28 | System | Settings | `settings.general` | Server only (also edits this terminal's own settings file) |
| 29 | System | Backup | `system.backup` | Server only |
| 30 | Help | About | `help.about` | Placeholder |

Two more screens have no menu entry of their own: the **controlled register report**
(`reports.controlled`, opened from Reports) and the **patient card** (`patients.card`, opened from a
prescription or by search).

**Tally: 10 menu entries work without a server** (nine purely in-process, plus Products for its list
and batches), **17 need the API**, **3 are placeholders**.

---

## 4.2 Point of sale (`sales.pos`)

**In-process, built.** `SaleView.xaml` + `SaleViewModel` + `SaleGateway` → `EfSaleRepository` /
`EfSaleWriteRepository`.

Header: invoice number, date, time, drawer, notes, receiver, supplier, user. Grid: fixed empty rows,
code column first, then barcode, item name, unit, expiry, quantity, sale price, balance and line total.
Totals strip: count, subtotal, discount percent, discount, extra tax, net. Tender: cash, InstaPay,
wallet or credit — credit stays disabled until a customer is picked.

What the pharmacist does:

1. Types or scans a code and presses **Enter**. The line fills with the item, its batch and price; a
   code two items share opens a picker.
2. Or presses **F2** to search by name, code or generic; a result adds a line with its batch.
3. Presses **F3** for a customer (needed for credit), **F4** for an invoice discount percent, **F6** for
   same-ingredient alternatives, **F7** for a prescription, **F8** to hold the sale, **Esc** to clear a
   line.
4. Presses **Pay (F9)** to post and take payment, or **Save** to post without payment.

What it writes: `sales`, `sale_items`, `sale_item_batches` (the cost snapshot), `stock_balances`
(decremented), `stock_movements` (one `SALE` row per line), `sale_payments`, `number_sequences` (the
invoice number), `customer_ledger` when credit is used, and one `journal_entries` row with its lines.

Refusals, in the cashier's words: `OUT_OF_STOCK`, `BATCH_EXPIRED`, `PRESCRIPTION_REQUIRED`,
`CREDIT_LIMIT_EXCEEDED`, `CUSTOMER_BLACKLISTED`, `SHIFT_CLOSED`, `INVALID_TENDER`, `CUSTOMER_REQUIRED`.

Caveats: **no receipt prints** — only barcode labels print; the print path was removed (defect 22 in
`docs/defects.md`). The till opens a shift automatically when none is open. A sale with a mixed tender
posts its journal entry to a single account (5.2).

## 4.3 Return (`sales.returns`)

**In-process, built.** `ReturnView` + `ReturnViewModel` → `EfSalesReturnWriteRepository`.

Look a receipt up by number, see its lines, choose a quantity per line, tick whether each line goes back
on the shelf, give a reason, choose how the money goes back (cash or the customer's account), post.

What it writes: `sales_returns`, `sales_return_payments`, `sales_return_items`,
`sale_items.returned_quantity`, `stock_balances` and `stock_movements` (`SALES_RETURN_RESTOCK`, only for
restockable lines), `cash_movements` (`CASH_REFUND`, negative) against the **currently open** shift,
`customer_ledger` for a credit refund, and the journal entry.

Refusals: `RETURN_EXCEEDS_SOLD`, `NO_OPEN_SHIFT`, `INVALID_TENDER` for anything that is not cash or
credit, `FORBIDDEN` without `sales.refund`.

Caveat: the API's version of this route accepts InstaPay and wallet refunds; the in-process path does
not, because neither has a ledger yet. That is a real difference between the two paths.

## 4.4 Returns list (`sales.returnsList`)

**Server only, built.** `ReturnsListView` + `ReturnsListViewModel` over `GET /sales-returns`.

Returns in a date range with the original invoice, item count, reason, refund method, who posted it and
the total. Opening one shows its lines, quantities, refunds and the restock flag.

## 4.5 Shift (`sales.shift`)

**In-process, built.** `ShiftView` + `ShiftViewModel` → `ShiftGateway` → `EfShiftRepository`.

Open a shift with the counted float; see what the till took by tender, the expenses booked against it,
and every cash movement with its reason and who moved it; record a pay-in, a pay-out or an expense;
close with the counted cash. After closing it shows the expected cash, the counted amount and the
variance.

What it writes: `cash_sessions` (open and close, with `expected_closing_amount`,
`actual_closing_amount`, `variance`), `cash_movements` for pay-in/pay-out/expense.

The expected cash formula (`EfShiftRepository.CloseAsync`):
`opening_amount + sum(cash sale_payments for this shift) + sum(signed cash_movements for this shift)`.

## 4.6 Goods receiving (`purchases.receiving`)

**In-process, built.** `ReceivingView` + `ReceivingViewModel` → `ReceivingGateway` →
`EfReceivingWriteRepository`.

Search a product, add a receipt line with batch number, expiry, quantity, unit cost, optional bonus
quantity and shelf; post. The write creates the batch if it does not exist, the stock balance, the stock
movement and the supplier's ledger credit, in one transaction, and returns the receipt number.

What it writes: `goods_receipts`, `goods_receipt_items`, `batches` (with `effective_unit_cost`),
`stock_balances`, `stock_movements` (`PURCHASE_RECEIPT`, and `PURCHASE_BONUS` for free units),
`supplier_ledger` (credit), `purchase_orders.status` when the receipt belongs to an order, and a journal
entry (`DR 1200 Inventory / CR 2000 Accounts Payable`).

Refusals: `INVALID_REQUEST`, `NOT_FOUND`, over-receipt of an order line, `FORBIDDEN` without
`purchases.receive`.

## 4.7 Orders and suppliers (`purchases.orders`)

**In-process, built.** `OrdersView` + `OrdersViewModel` → `PurchasingGatewayFactory` →
`PurchasingDbGateway` (with an HTTP path when no database answers).

Raise purchase orders and see them with supplier, date, status, ordered value and received value; open
one to its lines with received and remaining quantities; receive it through the goods-receipt contract
with batch, bonus and shelf fields; list supplier returns with their credit. A reorder suggestion list
comes from `GET /reorder-suggestions` (items under their minimum stock with a sales rate and last cost)
and turns a supplier's group into a purchase order whose quantities the buyer edits.

What it writes: `purchase_orders`, `purchase_order_items`, `purchase_returns`,
`purchase_return_items`, `supplier_items`.

## 4.8 Supplier payments (`purchases.supplierPayments`)

**Server only, built.** Over `GET /supplier-balances`, `GET /supplier-payments`, `POST /supplier-payments`.

Every supplier with what was bought on posted receipts, what has been paid and what is still owed;
record a payment from the drawer, a safe, InstaPay or the wallet, with a reference.

What it writes: `payments` (`SUPPLIER_OUT`), `cash_movements` (`SUPPLIER_PAYMENT`, negative, cash only),
`supplier_ledger` (credit). **No journal entry.**

## 4.9 Products and batches (`catalog.medicines`)

**Mixed.** `ProductsView` + `ProductsViewModel` → `CatalogueGateway` → `EfCatalogueRepository` for the
grid; `ApiClient` for the detail, the label data and the quarantine call.

The grid lists every item with on-hand, units sold in 30 and 90 days, consumption per day and the last
sale date, sortable by consumption (**F3**). Selecting an item shows its batches with expiry, on-hand
and cost. **New (F3)** and **Edit (F4)** open a product dialog that saves through `POST/PUT /products`,
so creating and editing an item needs a server even though the list does not. **Quarantine** calls
`POST /traceability/batches/{id}/quarantine`, also server only. Label printing asks
`POST /labels/products` for the label data and prints locally.

What the edit writes: `medicines`, `medicine_units`, `medicine_barcodes`, `medicine_ingredients`,
`medicine_price_history` (a price change requires a reason and `medicines.change_price`).

## 4.10 Import items from a file (`catalog.import`)

**In-process, built.** `ProductImportView` + `ProductImportViewModel` → `LocalItemImportGateway` →
`EfItemImportWriter` (and `tools/Pharmacy.Importer` for a headless run).

Choose a CSV; **Preview (F5)** shows what each row will do (add, update, duplicate, error with a line
number); **Import (F9)** writes it. Required columns: `trade_name_en` and `price`. Optional:
`product_id`, `trade_name_ar`, `company`, `category`, `dosage_form`, `route`, `strength`, `pack_size`,
`primary_barcode`, `cost`, `quantity`, `expiry`, `ingredients`, description columns.

What it writes: `medicines`, `medicine_units` (pack and base unit), `medicine_barcodes`, `ingredients`,
`medicine_ingredients`, `manufacturers`, `categories`, `tax_rates` (looked up), and — when a row carries
a quantity — `batches`, `stock_balances` and a `stock_movements` opening row. Idempotent: a row whose
barcode or name+company already exists is a duplicate and is skipped.

## 4.11 Stock count (`inventory.count`)

**In-process, built.** `StockCountView` + `StockCountViewModel` → `EfStockCountWriteRepository` +
`EfSaleRepository`.

Build a count sheet from the item search (**F2**; a single match adds straight away): one row per batch
with code, item, batch, expiry, system quantity, an editable counted quantity, the difference (red
short, green over) and an optional per-line reason ("No reason given" in italic when a line moved
without one). Counted defaults to the system quantity, so an untouched line is a zero difference.

Totals strip: lines, system total, counted total, net difference, variances.
**Start count (F9)** records the count and locks the sheet to the snapshot. Posting with any difference
parks it as **Pending approval** for a named approver, who applies it with **Approve (F9)**; a count with
no difference posts straight through. **Recount variances** keeps only the differing lines and starts a
new count linked to the original, which the server closes as superseded when the recount is approved.
**F5** refreshes, **New count** clears.

What it writes: `stock_counts`, `stock_count_items`, then on approval `stock_movements`
(`ADJUSTMENT_GAIN` / `ADJUSTMENT_LOSS`) and `stock_balances`.

Refusals: an empty sheet, a negative counted quantity, posting a difference without an approver,
approving your own count (`SELF_APPROVAL`), a second post, a superseded count.

Caveat: a count changes stock value and **posts no journal entry**, so the ledger's inventory value
drifts from the shelf (5.8).

## 4.12 Expiry management (`inventory.expiry`)

**In-process, built.** `ExpiryView` + `ExpiryViewModel` → `ExpiryGateway` → `EfExpiryRepository`.

Three horizon cards — next 30, 31–60, 61–90 days — each listing its batches sorted by days left with
item, batch, expiry, days left, on hand, cost value and status, each with its own total value at risk;
the header carries the 90-day total. Already-expired batches still in stock sit in the 30-day card with
negative days left.

Actions on a row: **Quarantine** or **Release** (`inventory.adjust`), **write into a draft supplier
return** (`purchases.create`) which moves no stock until posted, or **count this batch**, which puts it
on the stock-count sheet. Buttons the user's permissions do not cover are hidden, and the refusal stays
underneath.

What it writes: `batches.status` (`QUARANTINED`/`ACTIVE`), `stock_movements` (`QUARANTINE_IN`/`_OUT`),
`stock_balances`, `purchase_returns` (a draft).

## 4.13 Prescriptions and the controlled register (`clinical.prescriptions`)

**Server only, built.** Over `GET/POST /prescriptions`, `POST /prescriptions/{id}/validate`,
`POST /prescriptions/{id}/dispense`, `GET /controlled-register`.

Two tabs. The prescriptions tab records a prescription against a customer and its items in a dialog,
lists prescriptions with validity and status, shows the selected one's items with prescribed, dispensed
and remaining quantities, and dispenses a receipt against it (**F9**) showing the receipt number. The
controlled register tab lists the append-only MED-014 entries: sequence, date and time, medicine, class,
quantity, batch, patient, prescriber and licence, pharmacist, prescription and invoice.

What it writes: `prescriptions`, `prescription_items`, `sale_prescriptions`,
`controlled_register_entries` (when a controlled item is dispensed),
`prescription_items.dispensed_quantity`, `prescriptions.status`.

## 4.14 Patient card (`patients.card`)

**Mixed, built.** Over `GET /patients/{key}` and `PUT /patients/{key}/note`, with the sale lookup
in-process.

Open it from a prescription or by name, mobile or code (**F2**): the patient's details, prescriptions
with dates and doctors, medicines dispensed with quantities, controlled register entries, and the note
the pharmacy keeps — the only field the card writes. **New prescription** opens the entry dialog with
the patient fixed; **Dispense refill** takes the receipt that sold the refill and lets the dispense path
count it and write the register row. **F5** refreshes.

## 4.15 Customers (`customers.master`)

**Server only, built (list and edit dialog).** Over `GET/POST/PUT /customers`.

Search by name, code or mobile. The edit dialog is a tabbed card — general, discounts, contracts, extra
data — saving with a row-version guard. Delivery status and the remaining tabs are **not built**.

What it writes: `customers` (`full_name`, `phone`, `credit_limit`, `is_blacklisted`, address, consent).

## 4.16 Receivables (`customers.receivables`)

**Server only, built.** Over `GET /customers/receivables`, `GET /customers/{id}/statement`,
`POST /customers/{id}/payments`.

Every customer who owes money with the balance; a statement per customer; take a payment in cash,
InstaPay or wallet. What it writes: `payments` (`CUSTOMER_IN`), `customer_ledger` (credit),
`cash_movements` (`CUSTOMER_RECEIPT`, positive, cash only), `number_sequences` (`RCP-…`).

## 4.17 Delivery (`delivery.orders`)

**Server only, built (status only).** Over `GET/POST /delivery-orders` plus the dispatch and deliver
actions.

A delivery order per sale with address, courier, delivery fee and cash-on-delivery amount; assign a
courier, dispatch, mark delivered. What it writes: `delivery_orders.status`, `courier_id`,
`dispatched_at`, `delivered_at`.

**No money moves.** The delivery fee and the COD amount are stored and never settled: nothing writes
`settled_at`, no cash movement, no journal entry, no customer ledger row. Treat this screen as a
dispatch board, not a cash flow.

## 4.18 Cash movements (`finance.cash`)

**In-process, built.** `CashMovementsView` + `CashMovementsViewModel` → `ShiftGateway`.

The open shift's cash movements: pay in, pay out, the reason, who did it, and the drawer each movement
touched. What it writes: `cash_movements`, through `EfShiftRepository.AddMovementAsync`, which asks the
database whether the user holds `finance.manage_payments`.

## 4.19 Expenses (`finance.expenses`)

**Server only, built.** Over `GET /expenses`, `POST /expenses`, `PUT /expenses/{id}`,
`GET /expense-categories`, `GET /cash-containers`.

List expenses by category and date range; add one; correct one. What it writes: `expenses`,
`cash_movements` (`EXPENSE`, negative, cash only). A correction writes a second movement for the
difference rather than editing the ledger. **No journal entry.**

## 4.20 Dashboard (`dashboard.home`)

**Server only, built.** Three panels on one screen: batches that run out inside 90 days with days left,
items at or under their minimum stock with the shortfall, and the last seven days of sales. The totals
strip carries counts and today's receipts and money; **F5** refreshes. Read-only.

## 4.21 Reports (`reports.center`)

**Server only, built.** Over `GET /reports/{name}`: three tabs over one date range — sales summary by
day, stock on hand with the minimum stock, and profit (revenue, cost of the batches sold, refunds,
profit). Each tab has its own totals strip; **F5** runs them again. A fourth report, `expiry`, is served
by the API and used by the expiry screen.

## 4.22 Controlled register report (`reports.controlled`)

**Server only, built.** Over `GET /controlled-register`: every register entry in a date range with
sequence, date and time, medicine, class, quantity, batch, patient, prescriber, pharmacist,
prescription and invoice, plus the entry count and total quantity. **F5** reruns it.

## 4.23 Settings (`settings.general`)

**Server only for the server-side parts; local for the terminal's own file.**

What it actually does: shows and edits the API address and timeout, the barcode-label printer name,
label size and label field positions (saved to
`C:\ProgramData\PharmacyManagementSystem\client-settings.json`), the version, and the language. It also
shows the signed-in user's roles, active flag, lock state and last sign-in.

**Not built:** user management (the API has `GET/POST/PUT /api/v1/users` and `GET /api/v1/roles`; no
screen calls them), counters, printers other than the label printer, and an editor for `system_settings`
(`GET /api/v1/settings`, `PUT /api/v1/settings/{key}`).

## 4.24 Backup (`system.backup`)

**Server only, built.** Over `/api/v1/system/backup`.

Choose a folder, set how many copies to keep, **Back up now (F9)**, **F8** to restore the selected dump.
It needs `pg_dump`/`pg_restore` on the machine; when they are missing it says so and disables the
buttons. The API refuses a dump it did not write (name, manifest, SHA-256, and its own schema inside the
dump), then restores in a single transaction.

The portable build does not use this screen: its backup is "copy
`%LOCALAPPDATA%\PharmacyManagementSystem\data` while the program is closed", which
`windows-portable.yml` proves by making a sale, copying, restoring and checking the sale is gone.

## 4.25 The six basic-data screens

**Server only, all built.** Companies, Categories, Shelves and locations, Doctors, Couriers, Banks and
wallets — one shared core (`BasicDataCore.cs`) plus a thin view model each, over `/companies`,
`/categories`, `/storage-locations`, `/doctors`, `/couriers`, `/payment-accounts`.

All six share one shape: a search field, a grid, a totals strip (count, active count, the figure that
screen cares about) and an action row — New (F3), Edit (F4), Deactivate (F6), Refresh (F5). A record is
never deleted: it is deactivated, stays in the list with its Active column reading No, and the same
button turns it back on. One shared dialog (`MasterDialog`) does all six, with a field-level error under
the field that failed, Save on F9 and Cancel on Esc.

What they write: `manufacturers`, `categories`, `storage_locations`, `doctors`, `couriers`,
`payment_accounts` — with unique-name and stale-row-version errors coming back into the dialog's error
line.

## 4.26 Placeholders

Shortages (`inventory.shortages`), Suppliers master (`suppliers.master`) and About (`help.about`) open
`PlaceholderView`, an empty screen. `docs/defects.md` lists this as defect 12: "either real screens or
greyed out with a 'not built yet' hint".

## 4.27 The dialogs

| Dialog | Opened from | What it does |
| --- | --- | --- |
| `CustomerDialog` | F3 on the till, Customers | pick or create a customer |
| `CustomerPaymentDialog` | Receivables | take a payment against a customer |
| `ExpenseDialog` | Expenses | add or correct an expense |
| `DeliveryDispatchDialog` | Delivery | assign a courier and dispatch |
| `PrescriptionDialog` | Prescriptions, patient card | record a prescription and its items |
| `ReturnDetailDialog` | Returns list | one return's lines and restock flags |
| `ProductDialog` | Products | create or edit an item |
| `ProductImportWindow` | Products | the import screen in a window |
| `MasterDialog` | the six basic-data screens | one form for all six |
| `BarcodeLabelWindow` | Products, till | print barcode labels |
| `LoginWindow`, `ChangePasswordWindow` | start-up | sign in, change the first password |
| `FirstRunWindow` | the portable build's first start | provisioning progress |

## 4.28 So how many of the screens are done?

The design document numbers fifteen screens; `docs/screens.md` counts eighteen plus six basic-data
screens; the code has thirty menu entries. The honest tally:

| Status | Count | Which |
| --- | --- | --- |
| Built and works with no server | 9 | Point of sale, Return, Shift, Goods receiving, Orders and suppliers, Import items, Stock count, Expiry, Cash movements |
| Built, but its writes need the API | 1 | Products and batches (the grid and batches are local; create/edit/quarantine are not) |
| Built, needs the API | 17 | Returns list, Supplier payments, Customers, Receivables, Delivery, Prescriptions, Expenses, Dashboard, Reports, Settings, Backup, the six basic-data screens |
| Placeholder | 3 | Shortages, Suppliers master, About |
| Not built at all | — | user management, a separate product-search window (search is F2 inside the till), a quick-PIN lock screen, delivery status inside the customer card |

Read that as: **the counter side of the pharmacy works offline; the management side does not.**
