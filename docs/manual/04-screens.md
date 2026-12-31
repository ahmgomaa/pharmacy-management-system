# 4. Every screen

*Describes commit `2272844`.*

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
| **In-process, one API write** | The screen reads and writes the terminal's database, but one action still posts to the API. |
| **Placeholder** | Opens an empty screen. |

### The menu, exactly as it is

Twelve menu groups and **thirty-three entries**. Every screen is registered in
`src/Pharmacy.Desktop/ModuleRegistry.cs` (36 registrations); a screen registered but not in the menu
cannot be opened from it. The menu itself is `ShellViewModel.MenuDefinition`,
`src/Pharmacy.Desktop.Core/Modules/Shell/ShellViewModel.cs:13-25`.

| # | Menu | Entry | Screen id | State |
| --- | --- | --- | --- | --- |
| 1 | Sales | Point of sale | `sales.pos` | In-process |
| 2 | Sales | Returns | `sales.returns` | In-process |
| 3 | Sales | Sales returns | `sales.returnsList` | In-process |
| 4 | Sales | Shift | `sales.shift` | In-process |
| 5 | Purchases | Goods receiving | `purchases.receiving` | In-process |
| 6 | Purchases | Purchase invoices | `purchases.invoices` | In-process |
| 7 | Purchases | Orders and suppliers | `purchases.orders` | In-process |
| 8 | Purchases | Supplier payments | `purchases.supplierPayments` | In-process |
| 9 | Inventory | Products and batches | `catalog.medicines` | In-process |
| 10 | Inventory | Import items from a file | `catalog.import` | In-process |
| 11 | Inventory | Stock count | `inventory.count` | In-process |
| 12 | Inventory | Expiry | `inventory.expiry` | In-process |
| 13 | Prescriptions | Prescriptions and controlled register | `clinical.prescriptions` | In-process |
| 14 | Shortages | Shortage list | `inventory.shortages` | In-process (the orders screen, opened on its reorder tab) |
| 15 | Shortages | Consumption rates | `inventory.consumption` | In-process |
| 16 | Customers | Customers | `customers.master` | In-process |
| 17 | Customers | Receivables | `customers.receivables` | In-process |
| 18 | Customers | Delivery orders | `delivery.orders` | In-process |
| 19 | Suppliers | Suppliers | `suppliers.master` | In-process |
| 20 | Finance | Cash and drawer | `finance.cash` | In-process |
| 21 | Finance | Expenses | `finance.expenses` | In-process |
| 22 | Reports | Dashboard | `dashboard.home` | In-process |
| 23 | Reports | Reports | `reports.center` | In-process |
| 24 | Basic data | Companies | `basicdata.companies` | In-process |
| 25 | Basic data | Categories | `basicdata.categories` | In-process |
| 26 | Basic data | Shelves and locations | `basicdata.locations` | In-process |
| 27 | Basic data | Doctors | `basicdata.doctors` | In-process |
| 28 | Basic data | Couriers | `basicdata.couriers` | In-process |
| 29 | Basic data | Banks and wallets | `basicdata.accounts` | In-process |
| 30 | System | Settings | `settings.general` | In-process; the setting value is saved through the API |
| 31 | System | Backup | `system.backup` | In-process with the engine beside the program; the API without one |
| 32 | System | Audit log | `system.audit` | In-process |
| 33 | Help | About | `help.about` | Placeholder |

Three more screens have no menu entry of their own: the **patient card** (`patients.card`, opened
from a prescription or by search), the **controlled register report** (`reports.controlled`, opened
from Reports) and the **day close** (`reports.dayclose`, opened from the Reports menu).

**Tally: every menu entry works without a server.** 31 of the 33 read and write only the terminal's
database; Settings saves its setting value through the API; Backup asks the API only when the program
carries no database engine beside it. **One placeholder is left: About.**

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
   same-ingredient alternatives, **F7** for a prescription, **F8** to hold the sale, **F11** to record a
   lost sale, **Esc** to clear a line.
4. Presses **Pay (F9)** to post and take payment, or **Save** to post without payment.
5. Presses **F12** (or the rail's Edit invoice) to correct an invoice that is already posted: the number is
   asked for, the sale comes back onto the cart, the lines are changed, and F9 writes the correction.

What it writes: `sales`, `sale_items`, `sale_item_batches` (the cost snapshot), `stock_balances`
(decremented), `stock_movements` (one `SALE` row per line), `sale_payments`, `number_sequences` (the
invoice number), `customer_ledger` when credit is used, and one `journal_entries` row with its lines.
**F11** writes one `lost_sales` row instead: the name in the search box, quantity one, status `OPEN`, the
branch and the person who took the request. It moves no stock and no money.

**F12 corrects a posted sale** and writes no new invoice. The invoice number, the shift and the customer's
copy stay what they were, and the correction is a reversal and a repost in one transaction: a `REVERSAL`
`stock_movements` row per slice the sale took with the balance put back, a reversing `journal_entries` entry
of its own (the original is never edited: the grants revoke UPDATE on the journal for the application role),
the charge on the customer's account taken back before the corrected one is written, `sale_items`, `sale_item_batches` and `sale_payments` replaced, the corrected lines posted as
their own `SALE` movements and their own entry, and `sales` updated with `row_version + 1`. It needs
`sales.edit`, and it is refused for an invoice that has had a return taken against it, one that dispensed a
prescription, and one whose shift is already closed - in those cases the correction is a return, not an edit.

Refusals, in the cashier's words: `OUT_OF_STOCK`, `BATCH_EXPIRED`, `PRESCRIPTION_REQUIRED`,
`CREDIT_LIMIT_EXCEEDED`, `CUSTOMER_BLACKLISTED`, `SHIFT_CLOSED`, `INVALID_TENDER`, `CUSTOMER_REQUIRED`.

Caveats: the receipt prints from **Print** once a sale has posted, and **Reprint** rebuilds any written
invoice from the terminal's own tables by its number. The till opens a shift automatically when none is
open. A sale with a mixed tender posts its journal entry to a single account (5.2).

## 4.3 Return (`sales.returns`)

**In-process, built.** `ReturnView` + `ReturnViewModel` → `EfSalesReturnWriteRepository`.

Look a receipt up by number, see its lines, choose a quantity per line, tick whether each line goes back
on the shelf, give a reason, choose how the money goes back (cash or the customer's account), post.

What it writes: `sales_returns`, `sales_return_payments`, `sales_return_items`,
`sale_items.returned_quantity`, `stock_balances` and `stock_movements` (`SALES_RETURN_RESTOCK`, only for
restockable lines), `cash_movements` (`CASH_REFUND`, negative) against the **currently open** shift,
`customer_ledger` for a credit refund, and the journal entry.

Refusals: `RETURN_EXCEEDS_SOLD`, `NO_OPEN_SHIFT`, `INVALID_TENDER` for a card or Visa refund (neither has a
ledger, so that money has to come back outside the program), `FORBIDDEN` without `sales.refund`.

The refund goes back as cash, InstaPay, wallet or onto the customer's account, and the till's picker
offers all four. An InstaPay refund posts to 1020 Bank and a wallet refund to 1030 Mobile Wallet
Clearing (`EfSalesReturnWriteRepository.cs:453-456`).

## 4.4 Returns list (`sales.returnsList`)

**In-process, built.** `ReturnsListView` + `ReturnsListViewModel` over `SalesReturnGateway` →
`EfSalesReturnWriteRepository`, reading the terminal's own `sales_returns`.

Returns in a date range with the original invoice, item count, reason, refund method, who posted it and
the total. Opening one shows its lines, quantities, refunds and the restock flag.

## 4.5 Shift (`sales.shift`)

**In-process, built.** `ShiftView` + `ShiftViewModel` → `ShiftGateway` → `EfShiftRepository`.

Open a shift with the counted float; see what the till took by tender, the expenses booked against it,
and every cash movement with its reason and who moved it; record a pay-in, a pay-out or an expense;
hand the drawer to the next person while the shift is still open; close with the counted cash. After
closing it shows the expected cash, the counted amount and the variance.

What it writes: `cash_sessions` (open and close, with `expected_closing_amount`,
`actual_closing_amount`, `variance`), `cash_movements` for pay-in/pay-out/expense, and
`drawer_handovers` from the handover panel: the person handing the drawer over (who is signed in), the
person taking it, the expected cash read from the shift at the moment of the write, the counted amount,
and the variance the two of them signed. A handover moves no money: the drawer stays where it is and the
shift keeps running. It is refused for a closed shift, for the same person on both sides, and for an
account that is not active.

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

**In-process, built.** `SupplierPaymentsView` + `SupplierPaymentsViewModel` →
`SupplierPaymentsGateway` → `EfSupplierPaymentsRepository`.

Every supplier with what was bought on posted receipts, what has been paid and what is still owed;
record a payment from the drawer, a safe, InstaPay or the wallet, with a reference.

What it writes: `payments` (`SUPPLIER_OUT`), `cash_movements` (`SUPPLIER_PAYMENT`, negative, cash only),
`supplier_ledger` (credit), and a journal entry: **DR 2000 Accounts Payable / CR 1010 Cash Drawer**, or
CR 1020 Bank for a card or InstaPay payment (`EfSupplierPaymentsRepository.cs:177-181`).

## 4.9 Products and batches (`catalog.medicines`)

**In-process.** `ProductsView` + `ProductsViewModel` → `CatalogueGateway` → `EfCatalogueRepository`
for the grid, batches and the label data; `ProductGateway` → `EfCatalogueRepository` for the save;
`ExpiryGateway` → `EfExpiryRepository` for quarantine and release.

The grid lists every item with on-hand, units sold in 30 and 90 days, consumption per day and the last
sale date, sortable by consumption (**F3**). Selecting an item shows its batches with expiry, on-hand
and cost. **New (F3)** and **Edit (F4)** open a product dialog that saves into the terminal's database,
so creating and editing an item needs no server. **Quarantine** blocks the batch through the same
repository, and a batch that had no barcode gets an internal one made and stored here. Label printing
reads the label data from the catalogue and prints locally. The API calls these paths keep (the product
save, the quarantine, the label data) are only reached by a copy whose gateway is not configured.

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

The cost column and the two sentences that carry the total at risk are `inventory.view_cost`'s: without it
the list answers in full — it is the shelf's working list — and the money beside each batch is gone, from
the rows the screen holds and from the totals. A cashier keeps the list and loses the figure; an Inventory
Manager, a Pharmacy Manager, an Accountant and an Auditor hold the permission and see both.

What it writes: `batches.status` (`QUARANTINED`/`ACTIVE`), `stock_movements` (`QUARANTINE_IN`/`_OUT`),
`stock_balances`, `purchase_returns` (a draft).

## 4.13 Prescriptions and the controlled register (`clinical.prescriptions`)

**In-process, built.** `PrescriptionGateway` → `SqlPrescriptionStore` over the terminal's own tables
(`prescriptions`, `prescription_items`, `controlled_register_entries`).

Two tabs. The prescriptions tab records a prescription against a customer and its items in a dialog,
lists prescriptions with validity and status, shows the selected one's items with prescribed, dispensed
and remaining quantities, and dispenses a receipt against it (**F9**) showing the receipt number. The
controlled register tab lists the append-only MED-014 entries: sequence, date and time, medicine, class,
quantity, batch, patient, prescriber and licence, pharmacist, prescription and invoice.

What it writes: `prescriptions`, `prescription_items`, `sale_prescriptions`,
`controlled_register_entries` (when a controlled item is dispensed),
`prescription_items.dispensed_quantity`, `prescriptions.status`.

## 4.14 Patient card (`patients.card`)

**In-process, built, with one write still on the API.** Reads through `PatientsGateway` →
`SqlPatientsStore`; the sale a refill is dispensed against comes from `SaleGateway`, in-process.

Open it from a prescription or by name, mobile or code (**F2**): the patient's details, prescriptions
with dates and doctors, medicines dispensed with quantities, controlled register entries, and the note
the pharmacy keeps — the only field the card writes, saved in-process. **New prescription** opens the
entry dialog with the patient fixed and saves through the prescription store; **Dispense refill** takes
the receipt that sold the refill and lets the dispense path count it and write the register row, but
that one call still goes to `POST /prescriptions/{id}/dispense` through `ApiClient`
(`PatientCardViewModel.cs:347`), so it fails on a machine with no API. **F5** refreshes.

## 4.15 Customers (`customers.master`)

**In-process, built (list and edit dialog).** `CustomerGateway` → `EfCustomerWriteRepository`.

Search by name, code or mobile. The edit dialog is a tabbed card — general, discounts, contracts, extra
data — saving with a row-version guard. Delivery status and the remaining tabs are **not built**.

What it writes: `customers` (`full_name`, `phone`, `credit_limit`, `is_blacklisted`, address, consent).

## 4.16 Receivables (`customers.receivables`)

**In-process, built.** `CustomerGateway` over `EfCustomerWriteRepository`: the receivables list, the
statement per customer, and `TakePaymentAsync` for a payment in cash, InstaPay or wallet.

Every customer who owes money with the balance; a statement per customer; take a payment in cash,
InstaPay or wallet. What it writes: `payments` (`CUSTOMER_IN`), `customer_ledger` (credit),
`cash_movements` (`CUSTOMER_RECEIPT`, positive, cash only), `number_sequences` (`RCP-…`).

## 4.17 Delivery (`delivery.orders`)

**In-process, built (status only).** `DeliveryOrdersGateway` → `EfDeliveryOrdersRepository` for the
list and `EfDeliveryOrdersWriteRepository` for dispatch and delivery.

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

**In-process, built.** `ExpensesView` + `ExpensesViewModel` → `ExpensesGateway` →
`EfExpenseReadRepository` for the list, `ExpenseGateway` → `EfExpenseWriteRepository` for the write.

List expenses by category and date range; add one; correct one. What it writes: `expenses`,
`cash_movements` (`EXPENSE`, negative, cash only). A correction writes a second movement for the
difference rather than editing the ledger. It also posts a journal entry: **DR** the account the
expense category points at (5095 Cash Over / Short when the category names none) **/ CR 1010 Cash
Drawer** or 1020 Bank (`EfExpenseWriteRepository.cs:119-127`).

## 4.20 Dashboard (`dashboard.home`)

**In-process, built.** `ReportsGateway` → `SqlReportsStore` over the terminal's tables. Three panels on one screen: batches that run out inside 90 days with days left,
items at or under their minimum stock with the shortfall, and the last seven days of sales. The totals
strip carries counts and today's receipts and money; **F5** refreshes. Read-only.

## 4.21 Reports (`reports.center`)

**In-process, built.** `ReportsGateway` → `SqlReportsStore`: three tabs over one date range — sales summary by
day, stock on hand with the minimum stock, and profit (revenue, cost of the batches sold, refunds,
profit). Each tab has its own totals strip; **F5** runs them again. A fourth report, `expiry`, is served
by the API and used by the expiry screen.

Which permission each tab asks: the sales summary is `sales.view`, stock on hand and expiry are
`inventory.view`, and profit is `finance.view_profit`, so the till can open the screen and read the takings
and the shelf without seeing a margin. The expiry report also carries each batch's purchase cost, and that
column is `inventory.view_cost` on its own: without it the cost comes back empty, on the terminal and in
the API payload alike.

## 4.22 Controlled register report (`reports.controlled`)

**In-process, built.** `PrescriptionGateway` → `SqlPrescriptionStore.GetRegisterAsync`: every register entry in a date range with
sequence, date and time, medicine, class, quantity, batch, patient, prescriber, pharmacist,
prescription and invoice, plus the entry count and total quantity. **F5** reruns it.

## 4.23 Settings (`settings.general`)

**Server only for the server-side parts; local for the terminal's own file.**

What it actually does: shows and edits the API address and timeout, the barcode-label printer name,
label size and label field positions (saved to
`C:\ProgramData\PharmacyManagementSystem\client-settings.json`), the version, and the language. It also
shows the signed-in user's roles, active flag, lock state and last sign-in.

**Not built:** printers other than the label printer.

**Registers.** The sixth tab lists the tills of the branch — code, name, the drawer each one owns, and who
has its shift open — and adds one. Adding a register writes its cash drawer in the same transaction, so a
new till can open a shift straight away instead of being refused with `NO_CASH_CONTAINER`. The code is
the register's identity on an invoice and does not change; a register is turned off rather than deleted,
and one with an open shift is refused until the shift is closed. It needs `settings.manage`, and the API
serves the same list and writes on `GET /registers`, `POST /registers` and `PUT /registers/{id}`.

## 4.24 Backup (`system.backup`)

**In-process with the engine, over the API without one.** `LocalBackupGateway` when the program travels
with its own PostgreSQL (`AppHost.Engine`), `BackupApiClient` over `/api/v1/system/backup` when it does
not — an installed copy has no engine beside it, and a pharmacy's backup cannot depend on a server
being installed either way (`ModuleRegistry.cs:61-70`).

Choose a folder, set how many copies to keep, **Back up now (F9)**, **F8** to restore the selected dump.
It needs `pg_dump`/`pg_restore` on the machine; when they are missing it says so and disables the
buttons. The API refuses a dump it did not write (name, manifest, SHA-256, and its own schema inside the
dump), then restores in a single transaction.

The portable build uses this screen too. `LocalBackupGateway` dumps through the `pg_dump` beside the
engine, writes the manifest with the SHA-256 and keeps the last N copies; `windows-portable.yml` proves
it by making a sale, taking the dump, making one more sale, restoring, and checking that the second sale
is gone and the program still opens.

## 4.25 The six basic-data screens

**In-process, all built.** Companies, Categories, Shelves and locations, Doctors, Couriers, Banks and
wallets — one shared core (`BasicDataCore.cs`) plus a thin view model each, over
`InProcessBasicDataGateway`, which reads and writes the terminal's own tables and asks them for the
permission at the moment of the write.

All six share one shape: a search field, a grid, a totals strip (count, active count, the figure that
screen cares about) and an action row — New (F3), Edit (F4), Deactivate (F6), Refresh (F5). A record is
never deleted: it is deactivated, stays in the list with its Active column reading No, and the same
button turns it back on. One shared dialog (`MasterDialog`) does all six, with a field-level error under
the field that failed, Save on F9 and Cancel on Esc.

What they write: `manufacturers`, `categories`, `storage_locations`, `doctors`, `couriers`,
`payment_accounts` — with unique-name and stale-row-version errors coming back into the dialog's error
line.

## 4.26 Placeholders

Only one screen is a placeholder: About (`help.about`), which opens `PlaceholderView`, an empty screen.
The other two entries that used to be placeholders are real: **Shortages** opens the orders screen on
its reorder tab (`OrdersViewModel { OpenOnReorder = true }`), and **Suppliers** is a real screen over
the terminal's tables (`SuppliersView` + `SuppliersViewModel` → `SupplierPaymentsGateway`).
`docs/defects.md` still lists this as defect 12; in the code it is closed except for About.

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

## 4.28 Purchase invoices (`purchases.invoices`)

**In-process, built.** `PurchaseInvoicesView` + `PurchaseInvoicesViewModel` → `PurchaseInvoiceGateway` →
`EfPurchaseInvoiceRepository`.

The invoices the pharmacy has been given, as a list searchable by number or supplier. Opening one shows
its lines and totals and lets the accountant correct the cash paid, the company's discount and the real
purchase price; the sheet names who entered it and who last edited it. Saving needs `purchases.edit`.

What it writes: `supplier_invoices` and its line rows; it reads `payment_allocations` to show what a
supplier has already been paid against the invoice.

## 4.29 Consumption rates (`inventory.consumption`)

**In-process, built.** `ConsumptionRatesView` + `ConsumptionRatesViewModel` → `CatalogueGateway` →
`EfCatalogueRepository`.

Every item with units sold in 30 and 90 days, consumption per day and the last sale date, sorted by
consumption. It is the same read the shortage list's suggestions use, on a screen of its own.

## 4.30 Audit log (`system.audit`)

**In-process, built.** `AuditLogView` + `AuditLogViewModel` → `AuditLogGateway` → the terminal's
`audit_logs` table, which the application role may insert into and read but never update or delete.

Search the trail by action, table and date range: who did what, to which row, with the old and new
values, and whether it succeeded or was refused. Read-only, and it needs `audit.view`.

## 4.31 Day close (`reports.dayclose`)

**In-process, built.** `DayCloseView` + `DayCloseViewModel` → `EfDayCloseRepository.GetAsync`.

One business day on one sheet: receipts and sales total, the takings split by tender (cash, InstaPay,
wallet, credit), refunds, expenses, cash in and cash out, the opening float, the drawer the shift
expected, the drawer that was counted, and how many shifts opened and closed. The drawer's movements
are listed one by one underneath, because a pharmacist checks them that way. **Print** opens the
printer dialog; the screenshot harness writes the same sheet to a file instead.

## 4.32 So how many of the screens are done?

The design document numbers fifteen screens; `docs/screens.md` counts eighteen plus six basic-data
screens; the code has thirty-six registrations, thirty-three of them in the menu. The honest tally:

| Status | Count | Which |
| --- | --- | --- |
| Built and works with no server | 33 | every screen except Settings, the patient card's dispense refill and About |
| Built, with one write that still goes to the API | 2 | Settings (the setting value), Patient card (**Dispense refill**) |
| Placeholder | 1 | About |
| Not built at all | — | user management, a separate product-search window (search is F2 inside the till), a quick-PIN lock screen, delivery status inside the customer card |

The till, the stock room, the buying desk and the office all work on an installed machine now. The
things that do not: saving a setting value, and dispensing a refill from the patient card.
