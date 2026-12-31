# 3. The database, table by table

*Describes commit `486a7a8`.*

PostgreSQL 16, one database called `pms`, one schema (`public`), **93 tables**, one application role
called `pms_app`. The whole schema is one file:
`database/02_Database_Schema_PostgreSQL.sql`, 1,719 lines.

## 3.1 How the schema gets applied

```bash
createdb -U postgres pms
psql -U postgres -d pms -v ON_ERROR_STOP=1 -f database/02_Database_Schema_PostgreSQL.sql
psql -U postgres -d pms -v ON_ERROR_STOP=1 -f database/migrations/001_widen_item_text_columns.sql
psql -U postgres -d pms -v ON_ERROR_STOP=1 -f database/security/apply_pms_app_grants.sql
```

The installer does exactly this, then runs the seeder, then sets the administrator's password. The
portable build carries these same files **inside the program** (they are embedded resources in
`Pharmacy.Desktop.Core.csproj`) and unpacks them into `%LOCALAPPDATA%\PharmacyManagementSystem\database`.

The **table count is not written down** in the schema. CI counts `CREATE TABLE` statements in the file
and compares the live database to that number (`.github/workflows/ci.yml`), and
`tests/Pharmacy.IntegrationTests/HealthEndpointTests.cs` asserts the same. Adding a table therefore
means adding it to the schema file and nothing else. Note the two stale numbers in older pages: `docs/phase-1.md`
says the count "must print 90" and `docs/backup-restore.md` says 89. Both are out of date; the file
declares 93.

### Conventions used by every table

| Convention | Meaning |
| --- | --- |
| `id UUID PRIMARY KEY DEFAULT gen_random_uuid()` | every table's key is a UUID; `pgcrypto` supplies the default |
| `NUMERIC(18,2)` | money, in EGP |
| `NUMERIC(18,3)` | quantities in base units (a tablet, a millilitre) |
| `NUMERIC(18,6)` | unit conversion factor |
| `NUMERIC(9,6)` | tax rate (0.140000 = 14%) |
| `TIMESTAMPTZ` | every timestamp is stored in UTC |
| `row_version INTEGER NOT NULL DEFAULT 1` | optimistic concurrency; EF Core maps it as a concurrency token and the API returns `409 ROW_VERSION_CONFLICT` |
| `is_active` | master data is never deleted, only deactivated |
| `UNIQUE (id, branch_id)` | a redundant-looking unique key that exists so another table can carry a composite foreign key to `(id, branch_id)` and be prevented from mixing branches |

### Functions, triggers and indexes

| Object | What it does |
| --- | --- |
| `pms_normalize_arabic(text)` | lowers Arabic, folds `أ إ آ ٱ` to `ا`, `ى` to `ي`, `ة` to `ه`, strips diacritics, collapses whitespace. `IMMUTABLE`, so it can back a generated column and an index. |
| `pms_effective_expiry_date(date, precision)` | a batch whose expiry is known only to the month is sellable to the last day of that month |
| `pms_touch_updated_at()` | trigger function that sets `updated_at = NOW()`; attached to twelve mutable master tables |
| `idx_medicines_name_ar_norm_trgm` | GIN trigram index on the normalised Arabic name, so a search for "بانادول" finds "بنادول" |
| `idx_medicines_name_en_trgm` | the same for the English name |
| `idx_stock_available`, `idx_sales_date`, `idx_controlled_reg_date`, … | the access paths the screens actually use |

### Numbering

Receipt and document numbers come from `number_sequences`, keyed by `(document_type, branch_id,
period_key)` and incremented with `INSERT … ON CONFLICT … DO UPDATE`. Used document types: `SALE`
(`INV-2026-000123`), `CUSTOMER_RECEIPT` (`RCP-…`), plus per-table `*_number` columns for goods
receipts, purchase orders, returns, expenses and payments, each generated in code as
`PREFIX-yyyyMMdd-XXXXXX`.

---

## 3.2 Organization and identity — 15 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `branches` | the pharmacy itself | `code` (unique, `MAIN`), `name_en`, `name_ar`, `timezone`, `eda_license_number`. Everything else hangs off `branch_id`. |
| `registers` | a till/counter inside a branch | `branch_id` → branches, `register_code` (`POS-1`), unique per branch. `UNIQUE (id, branch_id)` lets `sales` and `cash_containers` reference the pair. |
| `roles` | the nine roles | `name` unique, `is_read_only` |
| `permissions` | the permission catalogue (39 codes) | `code` unique, `module`, `description` |
| `users` | people who sign in | `username` unique, `password_hash` (Argon2id), `license_number` (pharmacist licence), `failed_login_count`, `locked_until`, `must_change_password` |
| `branch_users` | which user may work in which branch | PK `(branch_id, user_id)`, `is_default` |
| `user_roles` | role assignment | PK `(user_id, role_id)`, `assigned_by` |
| `role_permissions` | role → permission | PK `(role_id, permission_id)` |
| `user_sessions` | one row per sign-in | `token_hash` unique (SHA-256 of the token, never the token), `token_type` (`DESKTOP_SESSION` or `OWNER_READ_ONLY`), `expires_at`, `revoked_at` |
| `login_events` | every sign-in attempt, append-only | `username_attempted`, `result` (`SUCCESS`, `INVALID_CREDENTIALS`, `LOCKED`, `DISABLED`, …) |
| `number_sequences` | document counters | PK `(document_type, branch_id, period_key)` |
| `idempotency_records` | a stored answer for a repeated request | `idempotency_key` unique, `request_hash`, `response_payload` |
| `approval_requests` | generic four-eyes queue | `operation_type`, `reference_id`, `requested_by`, `approved_by`, with `CHECK (approved_by <> requested_by)`. **No code writes it** (the stock count has its own approver columns). |
| `system_settings` | JSON settings, global or per branch | PK `setting_key`, `branch_id` nullable, `setting_value JSONB` |
| `system_jobs` | cron job registry | **No code reads or writes it.** |

## 3.3 Catalogue and pricing — 14 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `tax_rates` | VAT codes | `tax_code` (`EG-EXEMPT` 0%, `EG-VAT-14` 14%), `rate`, effective window |
| `categories` | item categories, optionally nested | `parent_id` → categories, unique `(parent_id, name_en)`. `name_ar` may be null (English-only categories exist in the owner's file). |
| `manufacturers` | companies | `name` unique, `name_ar`, `country` |
| `ingredients` | active ingredients | `name` unique (TEXT, because real ingredient lists run past 300 characters) |
| `medicine_routes` | 16 normalised routes (`ORAL`, `INJECTION_IV`, …) | PK is the `code` string |
| `storage_locations` | shelves, cabinets, bins | `branch_id`, `location_code` unique per branch, `zone`/`cabinet`/`shelf`/`bin` |
| `medicines` | the item master | `sku` unique, `name_en`, `name_ar`, generated `name_ar_normalized`, `category_id`, `manufacturer_id`, `default_location_id`, `route` → medicine_routes, `units_per_pack`, `tax_rate_id`, **`selling_price` is the tax-inclusive shelf price**, `prescription_required`, `controlled_class` (`NONE`/`SCHEDULE_1..3`/`PSYCHOTROPIC`), `minimum_stock` |
| `medicine_ingredients` | item ↔ ingredient, with strength | PK `(medicine_id, ingredient_id)` |
| `medicine_units` | how the item is counted and sold | `conversion_to_base` > 0, `is_base_unit`, `is_default_sale_unit`, `is_default_purchase_unit`. `UNIQUE (id, medicine_id)` guards the composite FK from `sale_items`. |
| `medicine_barcodes` | scanned codes | `barcode`, `barcode_type` (`EAN13`, `GS1_DATAMATRIX`, `INTERNAL`, …). Unique **per item, not globally**: a distributor prints one number on two pack sizes and the till handles that. |
| `medicine_price_history` | every price change with a reason | `selling_price`, `previous_price`, `changed_by`, `reason` (required) |
| `medicine_equivalents` | pharmacist-confirmed substitutes | PK `(medicine_id, equivalent_id)` with `CHECK (medicine_id < equivalent_id)` so a pair is stored once |
| `reference_price_entries` | imported official price lists | unique `(source_name, source_version, external_code)`. **No code writes it.** |
| `supplier_items` | a supplier's own code and last price for an item | unique `(supplier_id, medicine_id)`. Declared **after** the schema's `COMMIT;` at the end of the file. |

## 3.4 Stock and inventory — 13 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `batches` | one delivery lot of one item | `medicine_id`, `batch_number`, `expiration_date`, `expiry_precision` (`MONTH`/`DAY`), `effective_unit_cost` (landed cost with bonus units spread in), `status` (`ACTIVE`, `QUARANTINED`, `RECALLED`, `EXPIRED`, `CLOSED`). Unique `(medicine_id, batch_number, expiration_date)`. |
| `stock_balances` | how much of a batch is on the shelf in a branch | `branch_id`, `batch_id`, `on_hand`, `reserved`, `CHECK (reserved <= on_hand)`, unique `(branch_id, batch_id)` |
| `stock_reservations` | units held for a checkout or a suspended sale | `owner_type`, `expires_at`. **No code writes it.** |
| `stock_movements` | **the stock ledger, append-only** | `branch_id`, `batch_id`, `movement_type` (`SALE`, `SALES_RETURN_RESTOCK`, `PURCHASE_RECEIPT`, `ADJUSTMENT_LOSS`, `QUARANTINE_IN`, …), signed `quantity_change`, `reference_type`/`reference_id` pointing at the document |
| `stock_counts` | a counting session | `count_number` unique, `status` (`OPEN`, `PENDING_APPROVAL`, `APPROVED`, `CANCELLED`), `snapshot_at`, `counted_by`, `approved_by`, `parent_count_id` (a recount of another count), `CHECK (approved_by <> counted_by)` |
| `stock_count_items` | one line per batch | `snapshot_quantity`, `counted_quantity` (nullable: never counted), generated `difference` that is NULL when uncounted rather than silently zero, optional `reason` |
| `stock_adjustments` / `stock_adjustment_items` | a standalone adjustment or write-off | `status` (`DRAFT`, `PENDING_APPROVAL`, `APPROVED`, `POSTED`), `reason` required |
| `lost_sales` | demand for something not in stock | `requested_name` (may be an item not in the catalogue), `status`. Written by the till's lost-sale capture (F11). |
| `attachments` | uploaded files (prescriptions, invoices) | `owner_type`, `owner_id`, `storage_key`, `checksum_sha256`. **No code writes it.** |
| `medicine_identifiers` | GTIN/GS1/EDA registry numbers | **No code writes it.** |
| `package_serials` | serialised packs | `serial_number` unique, `status`. Written only by the quarantine path. |
| `traceability_events` | submissions of serial events to an authority | **No code writes it.** |

The stock rule the whole system obeys: **`stock_balances.on_hand` is the shelf, `stock_movements` is
the history, and they must agree.** `database/verify/reconciliation.sql` proves it (3.8).

## 3.5 Parties and purchasing — 10 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `suppliers` | distributors | `supplier_code` unique, `opening_balance`, `expiry_return_agreement`, `default_lead_time_days` |
| `customers` | patients who buy, and who buy on credit | `customer_code` unique, `credit_limit`, `is_blacklisted`, `loyalty_points_balance`, `national_id_encrypted`, `consent_at` (PDPL) |
| `purchase_orders` | what was ordered | `order_number` unique, `supplier_id`, `status` (`DRAFT`, `APPROVED`, `PARTIALLY_RECEIVED`, `RECEIVED`, `CANCELLED`) |
| `purchase_order_items` | ordered lines | `medicine_id`, `unit_id` (composite FK to `medicine_units`), `quantity`, `unit_cost` |
| `goods_receipts` | a delivery booked in | `receipt_number` unique, `purchase_order_id` nullable (a direct receipt has none), `supplier_id`, `status` (`DRAFT`, `POSTED`, `REVERSED`) |
| `goods_receipt_items` | delivered lines, and where cost is calculated | `batch_number`, `expiration_date`, `quantity_received`, `bonus_quantity`, `unit_cost`, `discount_amount`, generated `effective_unit_cost = ((qty × cost) − discount) / (qty + bonus)` |
| `supplier_invoices` | the supplier's paper invoice | unique `(supplier_id, invoice_number)`, `CHECK (total_amount = subtotal − discount + tax)`, `status` (`UNPAID`…) |
| `supplier_invoice_items` | invoice lines, optionally linked to a receipt line | `goods_receipt_item_id`, `line_total` |
| `purchase_returns` | stock going back (standard, or Egyptian expiry return) | `return_type` (`STANDARD`/`EXPIRY`), `deduction_percent`, `total_credit_amount`, `status` (`DRAFT`, `POSTED`, …) |
| `purchase_return_items` | returned lines | `batch_id`, `quantity`, `credit_amount` |

## 3.6 Selling, returns and cash — 10 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `cash_containers` | the three places cash sits | `container_type` (`DRAWER`, `PHARMACY_SAFE`, `OWNER_SAFE`), `register_id` set only for a drawer, `CHECK ((container_type = 'DRAWER') = (register_id IS NOT NULL))` |
| `cash_sessions` | a shift | `register_id`, `cash_container_id`, `opened_by`, `opening_amount`, `expected_closing_amount`, `actual_closing_amount`, `variance`, `status` (`OPEN`/`CLOSED`) |
| `drawer_handovers` | a signed shift handover | generated `variance`, `CHECK (outgoing_user_id <> incoming_user_id)`. Written by the shift screen's handover panel. |
| `sales` | the invoice header | `invoice_number` unique, `branch_id`, `register_id`, `cash_session_id`, `customer_id`, `cashier_id`, `subtotal` (tax-exclusive), `discount_amount`, `discount_percent`, `tax_amount`, `rounding_amount`, `total_amount`, `amount_due`, `payment_status`, `status`. `CHECK (total_amount = subtotal − discount + tax + rounding)`. |
| `sale_items` | invoice lines | `medicine_id`, `unit_id` (**always base units**), `display_unit_id` and `display_quantity` (what the receipt prints: 2 boxes), `unit_price` (tax-inclusive per base unit at sale time), `tax_rate`, `tax_amount`, `line_total`, `returned_quantity` |
| `sale_item_batches` | which batch paid for which line | `sale_item_id`, `batch_id`, `quantity`, `unit_cost` (a snapshot of the batch cost). **This is the only authoritative source of cost of goods sold.** |
| `sale_payments` | the tender | `payment_method` (`CASH`, `INSTAPAY`, `WALLET`, `CREDIT`), `amount`, `tendered_amount`, `change_amount`, `cash_session_id` |
| `sales_returns` | a return header | `return_number` unique, `original_sale_id`, `cash_session_id`, `reason`, `total_refund`, `status` |
| `sales_return_payments` | how the money went back | `payment_method`, `amount` |
| `sales_return_items` | returned lines | `sale_item_id`, `batch_id`, `quantity`, `refund_amount`, `tax_reversed`, `discount_reversed`, `restockable` (never auto-restocked) |

## 3.7 Clinical — 9 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `doctors` | prescribers | `branch_id`, `full_name`, `clinic`, `license` |
| `prescriptions` | a prescription | `prescription_number` unique, `customer_id` nullable, `doctor_id` nullable, `patient_name`, `prescriber_name`, `prescriber_license`, `issue_date`, `valid_until`, `refills_allowed`, `refills_used`, `status` (`PENDING`, `VALIDATED`, `REJECTED`, `EXPIRED`, `EXHAUSTED`) |
| `sale_prescriptions` | which invoice dispensed which prescription | PK `(sale_id, prescription_id)` |
| `prescription_items` | prescribed lines | `medicine_id`, `prescribed_quantity`, `dispensed_quantity`, `dose`, `frequency`, `duration`, `instructions` |
| `controlled_register_entries` | **the MED-014 register, append-only** | `register_seq` unique per branch, `sale_id`, `sale_item_id`, `prescription_id`, `medicine_id`, `batch_id`, `controlled_class`, `quantity_dispensed`, `patient_name`, `prescriber_name`, `prescriber_license`, `pharmacist_id` |
| `patient_notes` | the note the pharmacy keeps on a patient | PK is a string key: `customer:<uuid>` or `name:<name>` |
| `interaction_dataset_versions` | versioned drug-interaction datasets | **No code writes it.** |
| `interaction_rules` | the interaction rules | canonical `ingredient_a_id < ingredient_b_id`. **No code writes it.** |
| `dispensing_checks` | append-only log of interaction warnings | **No code writes it.** |

The interaction checker therefore does not exist yet: the tables are ready and nothing fills them.

## 3.8 Money and the books — 11 tables

| Table | Purpose | Key columns and relationships |
| --- | --- | --- |
| `expense_categories` | rent, utilities, salaries, … | seeded with 7 |
| `accounts` | the chart of accounts | `account_code` unique, `account_type` (`ASSET`, `LIABILITY`, `EQUITY`, `REVENUE`, `EXPENSE`), `is_system`. Seeded with 21 accounts (see 5.1). |
| `payment_accounts` | the pharmacy's banks and wallets | `kind` (`BANK`/`WALLET`), unique `(branch_id, name)` |
| `expenses` | money out of the drawer or a safe | `expense_number` unique, `category_id`, `amount`, `payment_method` (`CASH`, `INSTAPAY`, `WALLET`), `cash_container_id`, `cash_session_id`, `status` |
| `payments` | a payment to a supplier or a receipt from a customer | `payment_direction` (`CUSTOMER_IN`/`SUPPLIER_OUT`), exactly one of `supplier_id`/`customer_id` by CHECK, `cash_container_id`, `cash_session_id` |
| `payment_allocations` | which invoice a payment settles | exactly one of `supplier_invoice_id`/`sale_id`. Not written by any code yet. |
| `supplier_ledger` | append-only: what the pharmacy owes each supplier | `debit`/`credit` (never both), `balance_after`, `document_type`/`document_id` |
| `customer_ledger` | append-only: what each customer owes | same shape |
| `cash_movements` | append-only cash movements per container | `movement_type` (`OPENING`, `CUSTOMER_RECEIPT`, `CASH_REFUND`, `EXPENSE`, `SUPPLIER_PAYMENT`, `TRANSFER_IN`, `TRANSFER_OUT`, `OWNER_DRAW`, `ADJUSTMENT`), **signed** `amount` (+ in, − out) |
| `journal_entries` | one double-entry header per money event | `entry_number` unique, `source_type`, `source_id`, `status` (`POSTED`), `posted_by` |
| `journal_lines` | the debit and credit lines | `account_id`, `debit`, `credit`, `CHECK (NOT (debit > 0 AND credit > 0))` and `CHECK (debit > 0 OR credit > 0)` |

Note what is **not** in `cash_movements.movement_type`: there is no `CASH_SALE`. A cash sale is a row
in `sale_payments`; the shift's expected cash adds those up. That is why `EfShiftRepository.CloseAsync`
reads two sources (`sale_payments` for cash takings, `cash_movements` for everything else).

## 3.9 Operations — 3 tables

| Table | Purpose |
| --- | --- |
| `audit_logs` | append-only audit trail: `action`, `entity_name`, `entity_id`, `old_values`/`new_values` JSONB, `result` (`SUCCESS`, `DENIED`, `FAILED`). Written by the API's `RequirePermissionAttribute` on a refusal and by `AuditWriter`. |
| `notifications` | in-app notifications with a `dedupe_key`. **No code writes it.** |
| `backup_logs` | one row per backup attempt, written by the API's `BackupService` |

## 3.10 Delivery, insurance and other surfaces — 8 tables

| Table | Purpose | Status |
| --- | --- | --- |
| `couriers` | delivery riders | used by the delivery screens and API |
| `delivery_orders` | a sale going out for delivery | `sale_id` unique, `delivery_address`, `delivery_fee`, `cod_amount`, `status` (`PENDING` → `ASSIGNED` → `OUT_FOR_DELIVERY` → `DELIVERED`). No money moves. |
| `insurance_companies`, `customer_insurance`, `insurance_claims` | insurance billing | **unused** |
| `loyalty_point_transactions` | loyalty points | **unused** |
| `tax_document_submissions` | Egyptian e-invoicing submissions | **unused** |
| `barcode_label_templates` | label layouts | **unused**; the label printer uses code-side layout instead (`Pharmacy.Desktop.Core/Printing`) |

**Nineteen of the 93 tables are never named in any C# file** under `src/` or `tools/`:
`approval_requests`, `system_jobs`, `reference_price_entries`, `stock_reservations`, `lost_sales`,
`attachments`, `drawer_handovers`, `interaction_dataset_versions`, `interaction_rules`,
`dispensing_checks`, `notifications`, `barcode_label_templates`, `insurance_companies`,
`customer_insurance`, `insurance_claims`, `loyalty_point_transactions`, `tax_document_submissions`,
`medicine_identifiers`, `traceability_events`. They are part of the target design, not of the
program.

## 3.11 Migrations

`database/migrations/` holds numbered SQL files applied **after** the schema, in filename order, on
every install and on every CI run. They must be idempotent.

Only one exists at this commit: `001_widen_item_text_columns.sql`. It widens `medicines.generic_name`,
`ingredients.name`, `ingredients.name_ar` to `TEXT` and `categories.name_en`/`name_ar` to
`VARCHAR(300)`, because the owner's real item file carries an ingredient list of 772 characters and a
category name of 260, and 105 of his 38,728 rows were refused on length. Widening a type is a no-op on
a second run, so the file is safe to re-apply.

## 3.12 Grants: what the application may not do

`database/security/apply_pms_app_grants.sql` creates the `pms_app` login role, grants it
`SELECT, INSERT, UPDATE, DELETE` on everything, then **revokes `UPDATE`, `DELETE` and `TRUNCATE`** on
the ledgers that must never change:

```
audit_logs, dispensing_checks, stock_movements, controlled_register_entries,
customer_ledger, supplier_ledger, cash_movements, journal_entries, journal_lines, login_events
```

A correction is therefore a new row, never an edit — which is exactly what a pharmacy's books and a
controlled-drug register require. The desktop connects as `pms_app`
(`Host=localhost;Port=5432;Database=pms;Username=pms_app;Password=pms_app` by default, from
`DatabaseConnection.Default`), so the same limit applies to the program itself. The installer sets the
role's password; a `pg_restore --no-privileges` needs this script re-run afterwards.

## 3.13 The reconciliation query

`database/verify/reconciliation.sql` must return **zero rows** on a healthy database. It runs in CI
after the tests and fails the build if anything drifts. It has three checks:

1. **`STOCK_DRIFT`** — for every `(branch_id, batch_id)` in `stock_balances`, `on_hand` must equal the
   sum of `quantity_change` in `stock_movements`.
2. **`STOCK_LEDGER_WITHOUT_BALANCE`** — a batch with movements but no balance row. This check was
   added because check 1 only compares rows that exist: a return that wrote its movement and never put
   the piece back on the shelf used to pass silently.
3. **`GL_UNBALANCED`** — for every journal entry, `SUM(debit) = SUM(credit)`.

```bash
psql -h localhost -U postgres -d pms -tAf database/verify/reconciliation.sql
```

What it does **not** check: that inventory value in the ledger matches inventory value in the stock
(no such comparison exists), and that every money event posted an entry (it does not — see
[05-money.md](05-money.md)).

## 3.14 What the seed creates

`src/Pharmacy.Seeding/Seeder.cs` runs on the installer's step 6/8 and on the program's first run in the
portable build. It is idempotent — it asks the database what it already has:

| Seeded | Detail |
| --- | --- |
| Permissions | 39 codes across Sales, Catalog, Inventory, Purchasing, Customers, Clinical, Basic data, Finance, Approvals, Identity, Operations, Owner |
| Roles | 9, with the grant sets in 1.1; `System Administrator` receives every permission |
| Branch | `MAIN` / "Main Pharmacy" / "الصيدلية الرئيسية", `Africa/Cairo` |
| Register | `POS-1` "Counter 1" |
| Cash containers | `Main Till Drawer` / درج الكاشير الرئيسي, `Pharmacy Safe` / خزينة الصيدلية, `Owner Safe` / خزينة المنزل |
| Supplier | `SUP-001` "Default Supplier", so a fresh install can book a delivery |
| Medicine routes | the 16 normalised routes with Arabic names |
| Expense categories | Rent, Utilities, Salaries, Supplies, Delivery, Maintenance, Miscellaneous |
| Settings | 9 keys, including `pos.cash_rounding_increment`, `returns.standard_window_days` (14), `security.session_idle_timeout_minutes` (15) |
| Users | `admin` (System Administrator), `pharmacist` (Pharmacist), `cashier` (Cashier) |

The admin password comes from `PMS_ADMIN_PASSWORD` or `--admin-password=`. With neither, the seeder
generates one, prints it once, and marks the account `must_change_password`. A fixed password is only
allowed with `--ci`, where the database is thrown away at the end of the run.

The schema itself also seeds the 9 role names, the 2 tax rates and the 21 accounts, inside
`02_Database_Schema_PostgreSQL.sql`.
