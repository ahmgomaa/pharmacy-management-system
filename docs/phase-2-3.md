# Phase 2 & 3 — Database seeds, security, sessions, RBAC, and domain rules

Builds on the Phase 1 walking skeleton with complete Release 1 database seeding, DB-backed session revocation, server-side RBAC and branch scoping, append-only audit logging, and pure domain arithmetic rules.

## What was added

### Database & Seeds (Phase 2)
- `tools/Pharmacy.Seeder` expanded (fully idempotent):
  - All **37 RBAC permissions** across Identity, Sales, Catalog, Inventory, Purchasing, Customers, Clinical, Finance, Approvals, Operations, and Owner (R2).
  - Role-to-permission grants for all **9 roles** (4 R1 + 5 R2).
  - Default `POS-1` register and the **3 Egyptian pharmacy cash containers**: `DRAWER` (`درج الكاشير الرئيسي`), `PHARMACY_SAFE` (`خزينة الصيدلية`), `OWNER_SAFE` (`خزينة المنزل`).
  - **16 normalized `medicine_routes`** (`ORAL`, `INJECTION`, `INJECTION_IV`, `INJECTION_IM`, `INJECTION_SC`, `TOPICAL`, `OPHTHALMIC`, `OTIC`, `NASAL`, `INHALATION`, `RECTAL`, `VAGINAL`, `SUBLINGUAL`, `TRANSDERMAL`, `DENTAL`, `OTHER`).
  - **7 default `expense_categories`** and **9 default `system_settings`**.
- `database/security/apply_pms_app_grants.sql` — idempotent runtime `pms_app` role grants revoking `UPDATE`/`DELETE`/`TRUNCATE` on append-only ledgers (`audit_logs`, `dispensing_checks`, `stock_movements`, `controlled_register_entries`, `customer_ledger`, `supplier_ledger`, `cash_movements`, `journal_entries`, `journal_lines`, `login_events`).
- `database/verify/reconciliation.sql` — stock balance vs movement sum and GL debit == credit check.
- `.github/workflows/ci.yml` updated to apply `pms_app` grants and verify reconciliation checks.

### Domain Entities & Pure Rules (`Pharmacy.Domain`)
- Entities: `Register`, `UserSession`, `AuditLog`, `SystemSetting`, `IdempotencyRecord`, `CashContainer`, `MedicineRoute`, `ExpenseCategory`.
- Rules (`Pharmacy.Domain/Rules`):
  - `ArabicNormalizer` — mirrors PostgreSQL `pms_normalize_arabic`.
  - `ExpiryDatePolicy` — `MONTH` vs `DAY` effective last sellable calendar day (`INV-015`).
  - `PricingRules` — pack+sub-unit conversion (`conv > 0` guard), tax-inclusive line/invoice math guaranteeing `total_amount = subtotal - discount_amount + tax_amount + rounding_amount`, optional 5-piaster cash rounding, `bonus_quantity` effective unit cost (`PUR-002`), and residual-exact sales return proration (`RET-002`).
  - `FefoAllocator` — deterministic FEFO sorting and manual newer-batch override detection.
  - `Gs1Parser` — parses GS1 DataMatrix (`]d2`, AIs `01`, `17`, `10`, `21`).

### Identity, Security, RBAC & Audit API (`Pharmacy.Application`, `Pharmacy.Infrastructure`, `Pharmacy.Api`)
- SHA-256-hashed `user_sessions` persisted on login (`DESKTOP_SESSION` vs `OWNER_READ_ONLY`).
- Middleware pipeline:
  - `CorrelationIdMiddleware` (`X-Correlation-Id`)
  - `ExceptionHandlingMiddleware` (`409 ROW_VERSION_CONFLICT`, safe `500 INTERNAL_ERROR`)
  - `SessionAndBranchMiddleware` — validates active session & user on every authenticated request (immediate revocation on logout/disable), isolates `OWNER_READ_ONLY` tokens to `GET /api/v1/overview/summary` + logout, validates `X-Branch-Id` against `branch_users`.
- `RequirePermissionAttribute` — enforces permission codes and writes `DENIED` entries to `audit_logs`.
- New endpoints:
  - `POST /api/v1/auth/logout`
  - `GET /api/v1/auth/sessions`
  - `DELETE /api/v1/auth/sessions/{id}`
  - `POST /api/v1/auth/change-password`
  - `GET /api/v1/users`, `GET /api/v1/users/{id}`, `POST /api/v1/users`, `PUT /api/v1/users/{id}`, `POST /api/v1/users/{id}/reset-password`
  - `GET /api/v1/roles`
  - `GET /api/v1/audit-logs`
  - `GET /api/v1/settings`, `PUT /api/v1/settings/{key}`

## Next phase
Phase 4 — Catalog (`medicines`, `medicine_units`, `medicine_barcodes`, `categories`, `manufacturers`, `storage_locations`, `medicine_equivalents`, `reference_price_entries`), `pg_trgm` Arabic fuzzy search, and `tools/Pharmacy.CatalogImporter` for `druglist.csv`.
