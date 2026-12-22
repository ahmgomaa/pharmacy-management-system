# 5. The money flows

*Describes commit `486a7a8`.*

Every money event in a pharmacy writes two kinds of record: the operational one (the invoice, the
return, the payment) and the accounting one (the journal entry). This chapter names both, for every
flow, and says plainly which flows do not post a journal entry at all.

## 5.1 The chart of accounts

Seeded by the schema (`database/02_Database_Schema_PostgreSQL.sql`, section 16). Codes are fixed and
`JournalWriter` refers to them by constant, so a wrong code is one mistake in one place.

| Code | Name | Type |
| --- | --- | --- |
| 1010 | Cash Drawer | asset |
| 1020 | Bank / Card Clearing | asset |
| 1030 | Mobile Wallet Clearing | asset |
| 1050 | Pharmacy Safe | asset |
| 1100 | Accounts Receivable | asset |
| 1150 | Expiry Claims Receivable | asset |
| 1200 | Inventory | asset |
| 1300 | Input VAT Receivable | asset |
| 2000 | Accounts Payable | liability |
| 2010 | GR/IR Clearing | liability |
| 2100 | Output VAT Payable | liability |
| 3100 | Owner Drawings | equity |
| 4010 | Sales Revenue | revenue |
| 4020 | Sales Returns | revenue (contra) |
| 4030 | Inventory Gain | revenue |
| 4090 | Rounding Variance Income | revenue |
| 5010 | Cost of Goods Sold | expense |
| 5020 | Non-Restockable Return Loss | expense |
| 5030 | Inventory Shrinkage & Expiry | expense |
| 5090 | Rounding Variance Expense | expense |
| 5095 | Cash Over / Short | expense |

Only **nine** of these twenty-one are ever posted to: 1010, 1100, 1200, 2000, 2100, 4010, 4020, 5010,
and nothing else. 1020, 1030, 1050, 1150, 1300, 2010, 3100, 4030, 4090, 5020, 5030, 5090, 5095 exist on
paper only.

## 5.2 How a journal entry is written

`src/Pharmacy.Infrastructure/Persistence/JournalWriter.cs`:

```csharp
await journal.PostAsync(branchId, userId, "SALE", saleId, "Sale " + invoiceNumber, lines, ct);
```

It does four things, in the same transaction as the business event:

1. drops lines that are zero on both sides;
2. refuses an entry with no lines;
3. refuses an entry whose debit total does not equal its credit total (to the piastre);
4. refuses a line naming an account code that is not in `accounts` and active.

Then it inserts one `journal_entries` row (`entry_number` = `JE-yyyyMMddHHmmss-XXXXXX`, `status`
`POSTED`) and one `journal_lines` row per line. Because it runs inside the caller's transaction, a
sale that commits cannot leave the ledger behind, and a rollback takes both back together.

There are exactly **three** call sites at this commit:

| Source type | Where | Flow |
| --- | --- | --- |
| `SALE` | `EfSaleWriteRepository.CreateAsync` | a posted sale |
| `SALES_RETURN` | `EfSalesReturnWriteRepository.CreateAsync` | a posted return |
| `GOODS_RECEIPT` | `EfReceivingWriteRepository.PostAsync` | a posted delivery |

Everything else in 5.3–5.8 posts nothing.

## 5.3 Sale

Code: `src/Pharmacy.Infrastructure/Persistence/EfSaleWriteRepository.cs` (392 lines), reached from the
till through `SaleGateway`, or through `POST /sales` when there is no database.

**The arithmetic**, in order:

1. The shelf price is tax-inclusive per **pack** (`medicines.selling_price`). The base-unit price is
   `selling_price / units_per_pack`, rounded to the piastre. If the cashier sells a box, the unit price
   is the base price × the unit's `conversion_to_base`.
2. `line_total = unit_price × units`.
3. `tax_amount = line_total − line_total / (1 + tax_rate)` — the tax is extracted from the inclusive
   price, not added.
4. `subtotal` = the sum of the lines' net amounts (line total minus tax).
5. `discount_amount = subtotal × discount_percent / 100`, and it may not exceed the subtotal.
6. `total = subtotal − discount_amount + tax`.
7. Payments must cover the total; the change is the difference on a cash tender.

**Refusals before anything is written**: no lines; a shift that is not open; a batch that is not
`ACTIVE`; a batch past its effective expiry (month-precision expiries last to the last day of the
month); a prescription-required or controlled item with no prescription; a unit the product does not
have; not enough on the shelf; a tender that is not cash/InstaPay/wallet/credit; a negative payment; a
credit sale with no customer, a blacklisted customer, or credit beyond the limit.

**What it writes**, all inside one transaction:

| Table | What |
| --- | --- |
| `number_sequences` | `SALE` counter incremented; number is `INV-2026-000123` |
| `sales` | header, `status COMPLETED`, `payment_status PAID` |
| `sale_items` | one row per line, base-unit quantity plus display unit and quantity |
| `sale_item_batches` | the batch and its unit cost at the moment of sale (the COGS snapshot) |
| `stock_balances` | `on_hand` decremented with `AND on_hand >= quantity` in the WHERE clause; zero rows affected means the stock moved underneath and the whole sale rolls back |
| `stock_movements` | one `SALE` row per line, `quantity_change` negative |
| `sale_payments` | one row per tender |
| `customer_ledger` | a debit for the credit portion, with the balance after |
| `journal_entries` + `journal_lines` | the entry below |

**The journal entry:**

| Account | Debit | Credit |
| --- | --- | --- |
| 1010 Cash Drawer — or 1100 Accounts Receivable when the tender is credit | `total` | |
| 4010 Sales Revenue | | `subtotal − discount_amount` |
| 2100 Output VAT Payable | | `tax_amount` |
| 5010 Cost of Goods Sold | `cost` (sum of unit cost × quantity) | |
| 1200 Inventory | | `cost` |

Two honest limitations:

- The cash-or-receivable decision reads **the first payment's method**. A sale paid half cash and half
  on account posts the whole total to 1010, so the receivable is understated and the drawer overstated.
  Nothing in the tests covers a mixed tender's journal entry.
- There is no `CASH_SALE` row in `cash_movements`. The shift reads cash takings from `sale_payments`,
  which is consistent, but any report that sums `cash_movements` alone will miss every sale.

Idempotency: the till sends a sale id; a second request with the same id returns the sale already
stored instead of posting a second invoice (`SaleWriteIdempotencyTests`).

## 5.4 Sales return

Code: `EfSalesReturnWriteRepository.cs`, or `POST /sales/{id}/returns`.

Refunds are prorated from the original line, not recomputed from today's price: the repository takes
the line's `line_total`, `tax_amount` and quantity and returns `refund = line_total × qty / quantity`
with the tax and discount reversed proportionally, so a return of the last unit absorbs any rounding
residue (`PricingRules` in `Pharmacy.Domain/Rules`).

Rules: the quantity may not exceed what is left on the line (`RETURN_EXCEEDS_SOLD`); a refund needs an
open shift (`NO_OPEN_SHIFT`); the refund method is cash or the customer's account in-process (the API
also accepts InstaPay and wallet); a line marked restockable goes back on the shelf, one not marked
restockable does not (`sales_return_items.restockable` defaults to false).

What it writes: `sales_returns`, `sales_return_items`, `sales_return_payments`,
`sale_items.returned_quantity`, `stock_balances` and `stock_movements` (`SALES_RETURN_RESTOCK`),
`cash_movements` (`CASH_REFUND`, negative) for a cash refund, `customer_ledger` for a credit refund,
and the journal entry.

**The journal entry:**

| Account | Debit | Credit |
| --- | --- | --- |
| 4020 Sales Returns | `total_refund − tax_reversed` | |
| 2100 Output VAT Payable | `tax_reversed` | |
| 1010 Cash Drawer — or 1100 Accounts Receivable for a credit refund | | `total_refund` |
| 1200 Inventory | `restocked value` | |
| 5010 Cost of Goods Sold | | `restocked value` |

The last pair is written only when at least one line is restockable, and it is valued at the batch's
current `effective_unit_cost` rather than the cost on the original sale line. For a damaged return
(nothing restocked) the stock never left the shelf in the ledger and no loss is booked to 5020, even
though that account exists for exactly this.

## 5.5 Delivery

Code: `DeliveryOrdersController` (`POST /delivery-orders`, `/dispatch`, `/deliver`).

A delivery order carries `delivery_fee` and `cod_amount`, and the sale behind it is already posted.
Then: **nothing**. No cash movement, no journal entry, no customer ledger row, no supplier/ledger entry
for the courier. `settled_at` is never written by any code.

So today a delivery is a dispatch board: the pharmacist can see that an order went out and came back,
but the delivery fee is not revenue and the cash the courier collected is not in any drawer. A pharmacy
using deliveries would have to book the cash by hand as a pay-in.

## 5.6 Supplier payment

Code: `SupplierPaymentsController.Create` (`POST /supplier-payments`), used by the Supplier payments
screen.

Cash needs an open shift; InstaPay and wallet need no container. The payment is recorded for the
supplier, never allocated to a specific invoice (`payment_allocations` stays empty).

What it writes: `payments` (`SUPPLIER_OUT`), `cash_movements` (`SUPPLIER_PAYMENT`, negative, only for
cash, with the reference), `supplier_ledger` (credit, with the balance after).

**No journal entry.** The consequence: paying a supplier reduces the drawer and the payable in the
operational ledgers, but the general ledger still shows 2000 Accounts Payable at its old balance and
1010 Cash Drawer untouched. A trial balance built from `journal_lines` alone would not reconcile with
the cash the pharmacy actually has.

## 5.7 Expense

Code: `ExpensesController.Create` (`POST /expenses`), used by the Expenses screen.

Cash, InstaPay or wallet; a cash expense needs an open shift and posts a movement against the drawer.
A correction (`PUT /expenses/{id}`) never edits the ledger: it writes a second `EXPENSE` movement for
the difference.

What it writes: `expenses`, `cash_movements` (`EXPENSE`, negative, cash only).

**No journal entry**, and there is no expense account in the chart beyond 5010/5030 — the seeded
accounts have no "rent" or "utilities" account, so an expense cannot be posted to the right account
even by hand. This is the largest bookkeeping gap in the program.

## 5.8 Customer receipt (credit collection)

Code: `CustomerCreditController.TakePayment` (`POST /customers/{id}/payments`), used by Receivables.

The customer row is locked (`SELECT … FOR UPDATE`), the outstanding balance is read from
`customer_ledger`, the payment is refused when it exceeds the balance or when nothing is outstanding,
and a cash payment needs an open shift. The receipt number comes from `number_sequences`
(`CUSTOMER_RECEIPT`, `RCP-…`).

What it writes: `payments` (`CUSTOMER_IN`), `customer_ledger` (credit), `cash_movements`
(`CUSTOMER_RECEIPT`, positive, cash only).

**No journal entry.** Cash arrives in the drawer and the receivable falls in `customer_ledger`, but the
general ledger does not move.

## 5.9 Goods receipt

Code: `EfReceivingWriteRepository.PostAsync`, or `POST /goods-receipts`.

For each line: create the batch if it does not exist, compute the landed cost
(`effective_unit_cost = ((quantity × unit_cost) − discount) / (quantity + bonus)`), add the stock
balance, write a `PURCHASE_RECEIPT` movement (and a `PURCHASE_BONUS` movement for free units). Then the
delivery as a whole is booked as a debt: a `supplier_ledger` credit for
`sum((quantity + bonus) × unit_cost)` — the **delivered** value, not the invoiced value, because "a
number the supplier has not given yet does not make the goods free". When the receipt belongs to a
purchase order, the order's status is recomputed to `PARTIALLY_RECEIVED` or `RECEIVED`.

What it writes: `goods_receipts`, `goods_receipt_items`, `batches`, `stock_balances`, `stock_movements`,
`supplier_ledger`, `purchase_orders`, and the journal entry.

**The journal entry:**

| Account | Debit | Credit |
| --- | --- | --- |
| 1200 Inventory | `delivered value` | |
| 2000 Accounts Payable | | `delivered value` |

VAT on a purchase is not separated (no 1300 line), because the receipt carries a unit cost and a
discount, not a tax rate.

## 5.10 Shift, count and adjustment

| Event | What it writes | Journal entry |
| --- | --- | --- |
| Open a shift | `cash_sessions` (`opening_amount`, `status OPEN`) | none |
| Pay in / pay out | `cash_movements` (`ADJUSTMENT`-family type, signed) | none |
| Close a shift | `cash_sessions.expected_closing_amount`, `actual_closing_amount`, `variance` | none — the variance is stored, never posted to 5095 Cash Over / Short |
| Stock count approved | `stock_movements` (`ADJUSTMENT_GAIN`/`_LOSS`), `stock_balances` | none — the inventory value change never reaches 5030 Inventory Shrinkage & Expiry |
| Quarantine / release a batch | `batches.status`, `stock_movements` (`QUARANTINE_IN`/`_OUT`), `stock_balances` | none |

## 5.11 The summary

| Flow | Operational tables | Journal entry? | Debit | Credit |
| --- | --- | --- | --- | --- |
| Sale, cash | `sales`, `sale_items`, `sale_item_batches`, `sale_payments`, `stock_*` | **Yes** | 1010 total; 5010 cost | 4010 net; 2100 tax; 1200 cost |
| Sale, credit | the same plus `customer_ledger` | **Yes** | 1100 total; 5010 cost | 4010 net; 2100 tax; 1200 cost |
| Sale, mixed tender | the same | **Yes, wrong** | 1010 or 1100 for the whole total | as above |
| Sales return, cash | `sales_returns`, `sales_return_items`, `sales_return_payments`, `stock_*`, `cash_movements` | **Yes** | 4020 net; 2100 tax; 1200 restocked | 1010 refund; 5010 restocked |
| Sales return, credit | the same plus `customer_ledger` | **Yes** | as above | 1100 refund |
| Goods receipt | `goods_receipts`, `goods_receipt_items`, `batches`, `stock_*`, `supplier_ledger` | **Yes** | 1200 delivered | 2000 delivered |
| Supplier payment | `payments`, `supplier_ledger`, `cash_movements` | **No** | — | — |
| Expense | `expenses`, `cash_movements` | **No** | — | — |
| Customer receipt | `payments`, `customer_ledger`, `cash_movements` | **No** | — | — |
| Delivery | `delivery_orders` | **No** | — | — |
| Shift open/close, variance | `cash_sessions` | **No** | — | — |
| Stock count / adjustment | `stock_movements`, `stock_balances` | **No** | — | — |

**Three of eight money flows post to the books.** The trial balance is therefore not a statement of
the pharmacy's position; it is the position of the till's sales, returns and deliveries, and nothing
else. Anyone building a report on `journal_lines` must know that before trusting a number.

What it would take to close the gap, in the order that matters: an expense account per category and an
`EXPENSE` posting (5.7); a `SUPPLIER_PAYMENT` posting of `DR 2000 / CR 1010` (5.6); a
`CUSTOMER_RECEIPT` posting of `DR 1010 / CR 1100` (5.8); a shift-variance posting to 5095 (5.10); a
stock-count posting of `DR 5030 / CR 1200` (5.10); and a delivery settlement that takes the COD into
the drawer and the fee into revenue (5.5).
