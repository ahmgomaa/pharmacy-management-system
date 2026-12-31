# Audit remediation - 23 Dec 2026

What was done about `pharmacy_audit_report.md` and `state-at-stop-2026-12-22.md`, checked against the
repository as it stands (main `9542be2`), not against the older pins the documents used. Several findings
were already fixed on main; they are not re-listed as work here.

## Verification

| Check | Result |
| --- | --- |
| `dotnet build Pharmacy.sln -c Release` | 0 errors |
| Unit suite | 508 passed, 1 skipped, 0 failed |
| Integration suite (schema-built PostgreSQL) | 219 passed, 1 skipped, 0 failed (run twice) |
| `database/verify/reconciliation.sql` | no rows |

## Migrations added (idempotent, applied in filename order)

- `002_scope_sale_documents_to_branch.sql` - `sales.invoice_number` and `sales_returns.return_number`
  were globally unique while the sequences that issue them are per branch. The second branch to issue
  `INV-2026-000001` failed. Uniqueness is now `(branch_id, number)`.
- `003_cash_session_one_open_covers_reopened.sql` - `ux_cash_sessions_one_open` filtered
  `status = 'OPEN'` only, so a `REOPENED` shift and a new `OPEN` shift could share one register.
- `004_cost_precision_and_fk_indexes.sql` - `sale_item_batches.unit_cost` raised to `NUMERIC(18,4)` to
  match `batches.effective_unit_cost`, plus indexes on the hot foreign-key paths.

## Fixed in this pass

**Sales and the till**

- `POST /sales` and the desktop till run one writer. Cash over-tender is applied to the total, not to
  the drawer (`sale_payments.amount` is what was applied; tendered and change are stored beside it).
  VAT is charged on the discounted net, the header records `amount_due`/`payment_status`, credit is
  locked and re-checked, and the invoice is idempotent by sale id.
- Invoice expiry and year use the Cairo business date, not UTC.
- A discount above `pos.max_cashier_discount_pct` needs `sales.discount`.
- Desktop: the discount and the attempt id are sent, expired batches are skipped (using the batch's
  expiry precision), balances refresh after a sale, the cart selection casts the row type the grid
  actually holds, and a typed code no longer falls back to the first fuzzy match.

**Returns**

- Refunds are prorated by the invoice discount and the line's tax share, so a discounted VAT sale
  refunds exactly what was paid. The refund is paid out of the shift open now, never a closed one.
- Recalled/quarantined/expired batches cannot be restocked.
- Sale header and lines are locked, cumulative returned quantity is checked under the lock, stock is
  upserted, the return is numbered from the branch sequence, and the refund is split between cash and
  the customer's account without paying it twice.

**Reports**

- `expiry` is paginated with a real `totalCount`, uses `pms_effective_expiry_date`, and echoes `days`.
- `stock-on-hand` separates sellable (`Available`) from quarantined and expired units instead of
  counting them all as on hand.
- `profit` uses net-of-VAT revenue, invoice discounts, reverses COGS on restocked returns, and reports
  expenses and net profit. All report windows are Cairo days.
- `stock-on-hand`, `expiry` and `profit` are gated by `inventory.view` / `finance.view_profit`.

**Prescriptions**

- Dispense locks the prescription, the sale and its items, re-checks the idempotent link and the
  quantities under the lock, allocates the controlled register block atomically, and writes the
  register entries, refill counters and status in one transaction.

**Shifts and cash**

- A `REOPENED` shift is an open shift everywhere: opening, current shift, cash movements, expenses,
  supplier payments, customer receipts and the sale/return writers.
- Closing is one transaction that locks the session, recomputes expected cash, refuses a second close,
  posts the over/short to the books, and writes an audit row.
- Cross-branch close is refused at the controller.

**Receiving, stock, recall**

- An already-expired batch is refused, and a recalled/quarantined batch cannot receive stock.
- Over-receipt is checked per product across duplicate lines, and the purchase order is locked while it
  is received.
- Stock adjustments and count applications lock the shelf row, claim the document before applying it,
  create a missing balance instead of writing a loose movement, and refuse a count below reserved units.
- A recall locks the batch and every branch's balance, quarantines all branches (not only the caller's),
  and writes the movement with the unit cost. Alternatives exclude expired and reserved stock and match
  form/route/dosage.

**Identity and access**

- Failed sign-ins are counted in one atomic SQL statement; an expired lockout starts the count over.
- User creation is one transaction and validates roles/branches. A caller cannot grant - or act on - a
  user with permissions they do not hold, the last active administrator cannot be demoted or disabled,
  and role/branch changes are in the audit row.
- Audit writes clamp `entity_name` to its 80-character column instead of failing the request with a 500.
- `/api/v1/overview/summary` exists for the owner token, and the owner may change their temporary
  password. A session still on a temporary password may only change it or log out.
- JWT validation is pinned to HS256 and a production key must be at least 32 bytes. Login is rate limited
  per IP. Security headers and HTTPS/HSTS are enabled outside Development and Testing.

**Branch isolation**

- Sales, shifts, batches' stock, stock counts, delivery transitions, customer statements/receivables and
  audit-log reads are scoped to the caller's branch.

**Data and seed**

- `demo_catalogue_units.sql` gives the demo medicines the base unit they were missing.
- Direct-repository tests create their own branch instead of sharing one, and the register inserts that
  named non-existent columns were corrected.

## Still open (not claimed as fixed)

- ~~**The sale and the dispense are still two calls.**~~ Closed 30 Dec: a sale that carries a
  prescription dispenses inside its own transaction (`DispenseWithinAsync`), so the link, the dispensed
  quantities and the MED-014 register entry commit with the invoice or not at all. `/dispense` remains for
  a receipt that was posted without one, which is what the prescription screen's own flow uses.
- **The till still sells one batch per line.** A request that needs two batches is not split
  automatically (FEFO across batches).
- **No Z report and no cash-drawer pulse.** Receipts print and reprint; the Z report and the drawer pulse
  are still missing.
- **No sale void/cancel endpoint** and **no split-tender UI** (the writer accepts a list; the screen
  records one tender).
- **`system_settings` is still keyed by `setting_key` alone**, so per-branch overrides are impossible.
- **Batches do not enforce `MONTH` precision on the 1st of the month**, and the controlled register's
  class/composite-FK constraints are unchanged.
- **No clinical interaction/allergy checking** and no cold-chain handling.
- **The Tramal schedule in the demo catalogue** (`SCHEDULE_2`) is a domain classification that was not
  changed without an authoritative source.
- **A real pharmacist has still not used the program**, and multi-terminal support is not built.
