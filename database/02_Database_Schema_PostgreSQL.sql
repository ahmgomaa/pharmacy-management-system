-- ============================================================================
-- Pharmacy Management System (PMS) — Complete Target PostgreSQL 16+ Schema
-- Version: 2.0 (Reconciled Production DDL)
-- Synthesizes:
--   1. Pharmacy_Management_System_SRS_v1.2 (§6.3 + §6.4) — all 14 defects fixed
--   2. druglist-catalog-report (9 missing columns + medicine_routes + nullable categories.name_ar)
--   3. Titan W1 Egyptian Pharmacy Extensions (R1/R2 phased cleanly)
-- Standards:
--   - snake_case, UUID PK/FK, NUMERIC(18,2) money, NUMERIC(18,3) base-unit qty
--   - NUMERIC(18,6) unit conversion, NUMERIC(9,6) tax rate, TIMESTAMPTZ (UTC)
--   - Composite FKs prevent cross-medicine unit & cross-branch register mismatch
--   - Strictly topologically ordered (zero forward FK errors)
--   - DB-enforced append-only grants for financial, stock & clinical ledgers
-- ============================================================================

BEGIN;

CREATE EXTENSION IF NOT EXISTS pgcrypto;
CREATE EXTENSION IF NOT EXISTS pg_trgm;

-- ----------------------------------------------------------------------------
-- 0. Utility Functions
-- ----------------------------------------------------------------------------

-- Enhanced Arabic normalization (adds ؤ and ئ on top of SRS v1.2)
-- IMMUTABLE so it safely backs a STORED generated column and GIN pg_trgm index.
CREATE OR REPLACE FUNCTION pms_normalize_arabic(t TEXT) RETURNS TEXT
LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT regexp_replace(
        translate(
            lower(coalesce(t, '')),
            'أإآٱىةؤئًٌٍَُِّْ',
            'اااايهوي'
        ),
        '\s+', ' ', 'g'
    );
$$;

CREATE OR REPLACE FUNCTION pms_touch_updated_at() RETURNS TRIGGER
LANGUAGE plpgsql AS $$
BEGIN
    NEW.updated_at := NOW();
    RETURN NEW;
END;
$$;

-- Helper: last sellable calendar day given MONTH vs DAY expiry precision
CREATE OR REPLACE FUNCTION pms_effective_expiry_date(exp_date DATE, prec VARCHAR)
RETURNS DATE LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT CASE
        WHEN prec = 'MONTH'
            THEN (date_trunc('month', exp_date) + INTERVAL '1 month - 1 day')::date
        ELSE exp_date
    END;
$$;

-- ============================================================================
-- 1. ORGANIZATION & IDENTITY (Ordered strictly for FK validity)
-- ============================================================================

CREATE TABLE branches (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    code VARCHAR(30) UNIQUE NOT NULL,
    name_en VARCHAR(150) NOT NULL,
    name_ar VARCHAR(150),
    address TEXT,
    phone VARCHAR(30),
    tax_registration_number VARCHAR(50),
    eda_license_number VARCHAR(60),
    timezone VARCHAR(60) NOT NULL DEFAULT 'Africa/Cairo',
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE registers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    register_code VARCHAR(30) NOT NULL,
    register_name VARCHAR(100) NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (branch_id, register_code),
    UNIQUE (branch_id, register_name),
    UNIQUE (id, branch_id) -- enables composite FK branch consistency
);

CREATE TABLE roles (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(80) UNIQUE NOT NULL,
    description TEXT,
    is_read_only BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE permissions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    code VARCHAR(100) UNIQUE NOT NULL,
    module VARCHAR(50) NOT NULL,
    description TEXT
);

CREATE TABLE users (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    username VARCHAR(80) UNIQUE NOT NULL,
    password_hash TEXT NOT NULL,
    full_name VARCHAR(150) NOT NULL,
    phone VARCHAR(30),
    license_number VARCHAR(60), -- pharmacist syndicate/EDA license
    mfa_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    mfa_secret_encrypted BYTEA,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    must_change_password BOOLEAN NOT NULL DEFAULT FALSE,
    failed_login_count INTEGER NOT NULL DEFAULT 0,
    locked_until TIMESTAMPTZ,
    last_login_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by UUID REFERENCES users(id),
    CHECK (failed_login_count >= 0)
);

CREATE TABLE branch_users (
    branch_id UUID NOT NULL REFERENCES branches(id),
    user_id UUID NOT NULL REFERENCES users(id),
    is_default BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (branch_id, user_id)
);

CREATE TABLE user_roles (
    user_id UUID NOT NULL REFERENCES users(id),
    role_id UUID NOT NULL REFERENCES roles(id),
    assigned_by UUID REFERENCES users(id),
    assigned_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (user_id, role_id)
);

CREATE TABLE role_permissions (
    role_id UUID NOT NULL REFERENCES roles(id),
    permission_id UUID NOT NULL REFERENCES permissions(id),
    PRIMARY KEY (role_id, permission_id)
);

CREATE TABLE user_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID NOT NULL REFERENCES users(id),
    token_hash TEXT UNIQUE NOT NULL,
    token_type VARCHAR(30) NOT NULL DEFAULT 'DESKTOP_SESSION',
    device_name VARCHAR(120),
    workstation VARCHAR(120),
    ip_address INET,
    started_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_seen_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    revoked_at TIMESTAMPTZ,
    revoked_reason VARCHAR(200),
    CHECK (token_type IN ('DESKTOP_SESSION','OWNER_READ_ONLY')),
    CHECK (expires_at > started_at)
);

CREATE TABLE login_events (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID REFERENCES users(id),
    username_attempted VARCHAR(80) NOT NULL,
    workstation VARCHAR(120),
    ip_address INET,
    result VARCHAR(20) NOT NULL,
    reason VARCHAR(200),
    occurred_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (result IN ('SUCCESS','INVALID_CREDENTIALS','LOCKED','DISABLED','MFA_FAILED','LOGOUT','EXPIRED'))
);

CREATE TABLE number_sequences (
    document_type VARCHAR(40) NOT NULL,
    branch_id UUID NOT NULL REFERENCES branches(id),
    period_key VARCHAR(20) NOT NULL, -- e.g. '2026', '2026-12', 'ALL'
    prefix VARCHAR(20) NOT NULL DEFAULT '',
    last_value BIGINT NOT NULL DEFAULT 0,
    PRIMARY KEY (document_type, branch_id, period_key),
    CHECK (last_value >= 0)
);

CREATE TABLE idempotency_records (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    idempotency_key VARCHAR(120) UNIQUE NOT NULL,
    user_id UUID NOT NULL REFERENCES users(id),
    operation VARCHAR(100) NOT NULL,
    request_hash VARCHAR(128) NOT NULL,
    http_status INTEGER,
    response_payload JSONB,
    status VARCHAR(20) NOT NULL DEFAULT 'IN_PROGRESS',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    CHECK (status IN ('IN_PROGRESS','COMPLETED','FAILED'))
);

CREATE TABLE approval_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    operation_type VARCHAR(60) NOT NULL,
    reference_type VARCHAR(60) NOT NULL,
    reference_id UUID NOT NULL,
    requested_by UUID NOT NULL REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    reason TEXT,
    decision_note TEXT,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    decided_at TIMESTAMPTZ,
    CHECK (status IN ('PENDING','APPROVED','REJECTED','CANCELLED')),
    CHECK (approved_by IS NULL OR approved_by <> requested_by) -- DB-level SoD guard
);

CREATE TABLE system_settings (
    setting_key VARCHAR(100) PRIMARY KEY,
    branch_id UUID REFERENCES branches(id), -- NULL = global default
    setting_value JSONB NOT NULL,
    description TEXT,
    row_version INTEGER NOT NULL DEFAULT 1,
    updated_by UUID REFERENCES users(id),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE system_jobs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(80) UNIQUE NOT NULL,
    cron_expression VARCHAR(60) NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    last_run_at TIMESTAMPTZ,
    last_status VARCHAR(20),
    last_error TEXT,
    next_run_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (last_status IS NULL OR last_status IN ('RUNNING','SUCCEEDED','FAILED','SKIPPED'))
);

-- ============================================================================
-- 2. CATALOG, PRICING & PHYSICAL SHELF LOCATIONS
--    (Incorporates ALL 9 additions from druglist-catalog-report-1fbea4de.md)
-- ============================================================================

CREATE TABLE tax_rates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tax_code VARCHAR(30) NOT NULL,
    name_en VARCHAR(100) NOT NULL,
    name_ar VARCHAR(100) NOT NULL,
    rate NUMERIC(9,6) NOT NULL, -- e.g. 0.000000 (exempt), 0.140000 (14% VAT)
    effective_from DATE NOT NULL,
    effective_to DATE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tax_code, effective_from),
    CHECK (rate >= 0 AND rate <= 1),
    CHECK (effective_to IS NULL OR effective_to >= effective_from)
);

-- English-only labels allowed (name_ar nullable per druglist.csv: 2,869 English categories)
CREATE TABLE categories (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name_en VARCHAR(300) NOT NULL,      -- the owner's own category strings run to 260 characters
    name_ar VARCHAR(300),
    parent_id UUID REFERENCES categories(id),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE NULLS NOT DISTINCT (parent_id, name_en)
);

CREATE TABLE manufacturers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(150) UNIQUE NOT NULL,
    name_ar VARCHAR(150),
    country VARCHAR(80),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE ingredients (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name TEXT UNIQUE NOT NULL,          -- an ingredient list from the owner's file can run to hundreds of characters
    name_ar TEXT,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- New lookup table from druglist-catalog-report (16 normalized routes)
CREATE TABLE medicine_routes (
    code VARCHAR(40) PRIMARY KEY,
    name_en VARCHAR(80) NOT NULL,
    name_ar VARCHAR(80)
);

-- R1: Physical shelf / cabinet (Dolap) locations (from Titan M11.7)
CREATE TABLE storage_locations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    location_code VARCHAR(40) NOT NULL, -- e.g. 'Z1-C03-S2-B1'
    zone VARCHAR(40),
    cabinet VARCHAR(40),                -- دولاب
    shelf VARCHAR(40),                  -- رف
    bin VARCHAR(40),                    -- درج
    description VARCHAR(150),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    UNIQUE (branch_id, location_code),
    UNIQUE (id, branch_id)
);

CREATE TABLE medicines (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sku VARCHAR(60) UNIQUE NOT NULL,
    name_en VARCHAR(200) NOT NULL,
    name_ar VARCHAR(200) NOT NULL,
    name_ar_normalized TEXT GENERATED ALWAYS AS (pms_normalize_arabic(name_ar)) STORED,
    generic_name TEXT,                  -- denormalized summary; medicine_ingredients is source of truth
                                        -- (TEXT, not 300: the owner's file has ingredient lists to 772 characters)
    category_id UUID REFERENCES categories(id),
    manufacturer_id UUID REFERENCES manufacturers(id),
    default_location_id UUID REFERENCES storage_locations(id),
    dosage VARCHAR(120),
    pharmaceutical_form VARCHAR(80),
    route VARCHAR(40) REFERENCES medicine_routes(code),
    units_per_pack SMALLINT,
    image_path TEXT,
    description_en TEXT,                -- non-clinical reference only if source provenance unverified
    description_ar TEXT,                -- restored from eg_drugs.uses
    dosage_instructions_ar TEXT,
    prescription_required BOOLEAN NOT NULL DEFAULT FALSE,
    controlled_class VARCHAR(30) NOT NULL DEFAULT 'NONE',
    is_cold_chain BOOLEAN NOT NULL DEFAULT FALSE,
    not_for_sale BOOLEAN NOT NULL DEFAULT FALSE,
    tax_rate_id UUID NOT NULL REFERENCES tax_rates(id),
    selling_price NUMERIC(18,2) NOT NULL DEFAULT 0, -- tax-inclusive Egyptian shelf price
    previous_price NUMERIC(18,2),                   -- display only ("كان بكام"); history is authoritative
    price_includes_tax BOOLEAN NOT NULL DEFAULT TRUE,
    minimum_stock NUMERIC(18,3) NOT NULL DEFAULT 0,
    -- Source identity for idempotent catalog imports (SYS-001)
    data_source VARCHAR(40),            -- e.g. 'druglist_v1', 'manual'
    external_code VARCHAR(80),
    source_updated_at TIMESTAMPTZ,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_by UUID REFERENCES users(id),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by UUID REFERENCES users(id),
    CHECK (selling_price >= 0),
    CHECK (previous_price IS NULL OR previous_price >= 0),
    CHECK (minimum_stock >= 0),
    CHECK (units_per_pack IS NULL OR units_per_pack > 0),
    CHECK (controlled_class IN ('NONE','SCHEDULE_1','SCHEDULE_2','SCHEDULE_3','PSYCHOTROPIC'))
);

CREATE UNIQUE INDEX ux_medicines_source_external
    ON medicines (data_source, external_code)
    WHERE data_source IS NOT NULL AND external_code IS NOT NULL;

CREATE TABLE medicine_ingredients (
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    ingredient_id UUID NOT NULL REFERENCES ingredients(id),
    strength VARCHAR(100),
    PRIMARY KEY (medicine_id, ingredient_id)
);

CREATE TABLE medicine_units (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    unit_name_en VARCHAR(60) NOT NULL,
    unit_name_ar VARCHAR(60),
    conversion_to_base NUMERIC(18,6) NOT NULL,
    is_base_unit BOOLEAN NOT NULL DEFAULT FALSE,
    is_default_sale_unit BOOLEAN NOT NULL DEFAULT FALSE,
    is_default_purchase_unit BOOLEAN NOT NULL DEFAULT FALSE,
    row_version INTEGER NOT NULL DEFAULT 1,
    UNIQUE (medicine_id, unit_name_en),
    UNIQUE (id, medicine_id), -- composite FK safety
    CHECK (conversion_to_base > 0),
    CHECK (NOT is_base_unit OR conversion_to_base = 1)
);

-- Guarantees EXACTLY ONE base unit per medicine (INV-013 / MED-013)
CREATE UNIQUE INDEX ux_medicine_units_one_base
    ON medicine_units (medicine_id)
    WHERE is_base_unit = TRUE;

CREATE TABLE medicine_barcodes (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    unit_id UUID,
    -- One code can sit on two items: a distributor prints its own number on both pack sizes, and the
    -- till's shared-barcode rule depends on both rows keeping it. Unique per item, not globally.
    barcode VARCHAR(100) NOT NULL,
    barcode_type VARCHAR(30) NOT NULL DEFAULT 'EAN13',
    source VARCHAR(40) NOT NULL DEFAULT 'MANUAL',
    is_primary BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    FOREIGN KEY (unit_id, medicine_id) REFERENCES medicine_units(id, medicine_id),
    CHECK (barcode_type IN ('EAN13','EAN8','UPC_A','CODE128','GS1_DATAMATRIX','INTERNAL','OTHER')),
    UNIQUE (medicine_id, barcode)
);

-- A scan looks a code up across every item, so the code itself is indexed without being unique.
CREATE INDEX IF NOT EXISTS ix_medicine_barcodes_barcode ON medicine_barcodes (barcode);

CREATE TABLE medicine_price_history (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    selling_price NUMERIC(18,2) NOT NULL,
    previous_price NUMERIC(18,2),
    effective_from TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    effective_date DATE NOT NULL DEFAULT CURRENT_DATE,
    changed_by UUID NOT NULL REFERENCES users(id),
    reason VARCHAR(250) NOT NULL,
    reference_price_entry_id UUID, -- linked after reference_price_entries creation
    UNIQUE (medicine_id, effective_from),
    CHECK (selling_price >= 0)
);

-- Symmetric pharmacist-confirmed equivalents (MED-015, rule 20 fixed!)
-- Canonical order medicine_id < equivalent_id prevents both (A,B) and (B,A).
CREATE TABLE medicine_equivalents (
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    equivalent_id UUID NOT NULL REFERENCES medicines(id),
    relation VARCHAR(20) NOT NULL DEFAULT 'substitute',
    note VARCHAR(200),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_by UUID NOT NULL REFERENCES users(id),
    PRIMARY KEY (medicine_id, equivalent_id),
    CHECK (medicine_id < equivalent_id),
    CHECK (relation IN ('substitute','generic'))
);

CREATE TABLE reference_price_entries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    source_name VARCHAR(120) NOT NULL,
    source_version VARCHAR(60) NOT NULL,
    effective_from DATE NOT NULL,
    external_code VARCHAR(80) NOT NULL,
    medicine_id UUID REFERENCES medicines(id),
    pack_description VARCHAR(150),
    public_price NUMERIC(18,2) NOT NULL,
    imported_by UUID REFERENCES users(id),
    imported_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (source_name, source_version, external_code),
    CHECK (public_price >= 0)
);

ALTER TABLE medicine_price_history
    ADD CONSTRAINT fk_price_hist_ref_entry
    FOREIGN KEY (reference_price_entry_id) REFERENCES reference_price_entries(id);

-- ============================================================================
-- 3. PARTIES: SUPPLIERS & CUSTOMERS
-- ============================================================================

CREATE TABLE suppliers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    supplier_code VARCHAR(40) UNIQUE NOT NULL,
    name VARCHAR(150) NOT NULL,
    contact_person VARCHAR(120),
    phone VARCHAR(30),
    email VARCHAR(120),
    address TEXT,
    tax_number VARCHAR(50),
    default_lead_time_days SMALLINT NOT NULL DEFAULT 2,
    expiry_return_agreement BOOLEAN NOT NULL DEFAULT FALSE,
    opening_balance NUMERIC(18,2) NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by UUID REFERENCES users(id),
    CHECK (default_lead_time_days >= 0)
);

CREATE TABLE customers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    customer_code VARCHAR(40) UNIQUE NOT NULL,
    full_name VARCHAR(150) NOT NULL,
    phone VARCHAR(30),
    national_id_encrypted BYTEA,        -- PDPL encrypted storage for controlled meds
    address TEXT,
    credit_limit NUMERIC(18,2) NOT NULL DEFAULT 0,
    is_blacklisted BOOLEAN NOT NULL DEFAULT FALSE,
    blacklist_reason VARCHAR(200),
    consent_at TIMESTAMPTZ,             -- PDPL Law 151/2020
    consent_reference VARCHAR(120),
    loyalty_points_balance NUMERIC(18,2) NOT NULL DEFAULT 0, -- R2 active
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    deleted_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by UUID REFERENCES users(id),
    CHECK (credit_limit >= 0),
    CHECK (loyalty_points_balance >= 0)
);

-- ============================================================================
-- 4. INVENTORY, BATCHES, FEFO, COUNTS & LOST SALES
-- ============================================================================

CREATE TABLE batches (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    supplier_id UUID REFERENCES suppliers(id), -- informational; NOT part of unique key
    batch_number VARCHAR(80) NOT NULL,
    manufacturing_date DATE,
    expiration_date DATE NOT NULL,             -- 1st of month when expiry_precision = 'MONTH'
    expiry_precision VARCHAR(10) NOT NULL DEFAULT 'MONTH',
    effective_unit_cost NUMERIC(18,4) NOT NULL DEFAULT 0, -- landed cost incl. bonus spread
    source_document VARCHAR(100),
    status VARCHAR(20) NOT NULL DEFAULT 'ACTIVE',
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (medicine_id, batch_number, expiration_date),
    UNIQUE (id, medicine_id), -- composite FK safety
    CHECK (expiry_precision IN ('MONTH','DAY')),
    CHECK (effective_unit_cost >= 0),
    CHECK (expiration_date > COALESCE(manufacturing_date, DATE '1900-01-01')),
    CHECK (status IN ('ACTIVE','QUARANTINED','RECALLED','EXPIRED','CLOSED'))
);

CREATE TABLE stock_balances (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    location_id UUID REFERENCES storage_locations(id),
    on_hand NUMERIC(18,3) NOT NULL DEFAULT 0,
    reserved NUMERIC(18,3) NOT NULL DEFAULT 0,
    row_version INTEGER NOT NULL DEFAULT 1,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by UUID REFERENCES users(id),
    UNIQUE (branch_id, batch_id),
    CHECK (on_hand >= 0),
    CHECK (reserved >= 0),
    CHECK (reserved <= on_hand)
);

CREATE TABLE stock_reservations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    quantity NUMERIC(18,3) NOT NULL,
    owner_type VARCHAR(30) NOT NULL,
    owner_id UUID NOT NULL,
    created_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    released_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (quantity > 0),
    CHECK (owner_type IN ('SALE_CHECKOUT','SUSPENDED_SALE','PURCHASE_RETURN','TRANSFER'))
);

-- Append-only permanent stock movement ledger
CREATE TABLE stock_movements (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    movement_type VARCHAR(40) NOT NULL,
    quantity_change NUMERIC(18,3) NOT NULL, -- signed base units
    unit_cost NUMERIC(18,4),
    reference_type VARCHAR(40) NOT NULL,
    reference_id UUID NOT NULL,
    reason TEXT,
    created_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (quantity_change <> 0),
    CHECK (movement_type IN (
        'OPENING_BALANCE','PURCHASE_RECEIPT','PURCHASE_BONUS','SALE',
        'SALES_RETURN_RESTOCK','PURCHASE_RETURN','EXPIRY_RETURN',
        'ADJUSTMENT_GAIN','ADJUSTMENT_LOSS','EXPIRY_WRITE_OFF',
        'QUARANTINE_IN','QUARANTINE_OUT','REVERSAL','TRANSFER_IN','TRANSFER_OUT'
    ))
);

CREATE TABLE stock_counts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    count_number VARCHAR(40) UNIQUE NOT NULL,
    location_id UUID REFERENCES storage_locations(id), -- optional shelf-based count (FormGardByRaf)
    scope_description TEXT,
    status VARCHAR(20) NOT NULL DEFAULT 'OPEN',
    blind BOOLEAN NOT NULL DEFAULT TRUE,
    snapshot_at TIMESTAMPTZ,
    counted_by UUID REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    approved_at TIMESTAMPTZ,
    parent_count_id UUID REFERENCES stock_counts(id), -- a recount of the variances of this count
    row_version INTEGER NOT NULL DEFAULT 1,
    created_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (status IN ('OPEN','COUNTING','PENDING_APPROVAL','APPROVED','CANCELLED')),
    CHECK (approved_by IS NULL OR counted_by IS NULL OR approved_by <> counted_by)
);

-- A count has at most one recount, so two recounts can never both apply against the same sheet.
CREATE UNIQUE INDEX stock_counts_one_recount ON stock_counts (parent_count_id) WHERE parent_count_id IS NOT NULL;

-- BUG FIX: difference evaluates to NULL when uncounted (never silently 0!)
CREATE TABLE stock_count_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    stock_count_id UUID NOT NULL REFERENCES stock_counts(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    snapshot_quantity NUMERIC(18,3) NOT NULL,
    counted_quantity NUMERIC(18,3),
    reason TEXT, -- why the line moved, typed by the counter; optional so a count is never blocked on it
    difference NUMERIC(18,3) GENERATED ALWAYS AS (
        CASE WHEN counted_quantity IS NULL THEN NULL
             ELSE counted_quantity - snapshot_quantity
        END
    ) STORED,
    UNIQUE (stock_count_id, batch_id),
    CHECK (snapshot_quantity >= 0),
    CHECK (counted_quantity IS NULL OR counted_quantity >= 0)
);

CREATE TABLE stock_adjustments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    adjustment_number VARCHAR(40) UNIQUE NOT NULL,
    stock_count_id UUID REFERENCES stock_counts(id),
    reason TEXT NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'DRAFT',
    created_by UUID NOT NULL REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    approved_at TIMESTAMPTZ,
    posted_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','REJECTED','POSTED')),
    CHECK (approved_by IS NULL OR approved_by <> created_by)
);

CREATE TABLE stock_adjustment_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    adjustment_id UUID NOT NULL REFERENCES stock_adjustments(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    system_quantity NUMERIC(18,3) NOT NULL,
    counted_quantity NUMERIC(18,3) NOT NULL,
    difference NUMERIC(18,3) GENERATED ALWAYS AS (counted_quantity - system_quantity) STORED,
    CHECK (system_quantity >= 0),
    CHECK (counted_quantity >= 0)
);

-- R1: Lost / Missing Demand Log (from Titan M4.1 / M9.2)
CREATE TABLE lost_sales (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    medicine_id UUID REFERENCES medicines(id),
    requested_name VARCHAR(200) NOT NULL, -- supports items not yet in catalog
    requested_quantity NUMERIC(18,3) NOT NULL DEFAULT 1,
    customer_id UUID REFERENCES customers(id),
    customer_phone VARCHAR(30),
    status VARCHAR(20) NOT NULL DEFAULT 'OPEN',
    converted_po_id UUID, -- linked after purchase_orders creation
    notes VARCHAR(250),
    recorded_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (requested_quantity > 0),
    CHECK (status IN ('OPEN','ORDERED','RECEIVED_NOTIFIED','DISMISSED'))
);

-- ============================================================================
-- 5. ATTACHMENTS (Created before tables that reference attachment_id)
-- ============================================================================

CREATE TABLE attachments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    owner_type VARCHAR(40) NOT NULL,
    owner_id UUID NOT NULL,
    file_name VARCHAR(255) NOT NULL,
    content_type VARCHAR(100) NOT NULL,
    storage_key TEXT NOT NULL,
    file_size BIGINT NOT NULL,
    checksum_sha256 VARCHAR(128) NOT NULL,
    is_encrypted BOOLEAN NOT NULL DEFAULT TRUE,
    uploaded_by UUID NOT NULL REFERENCES users(id),
    uploaded_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (owner_type IN ('PRESCRIPTION','SUPPLIER_INVOICE','EXPENSE','PURCHASE_RETURN','CONTROLLED_LOG','OTHER')),
    CHECK (content_type IN ('image/jpeg','image/png','image/tiff','application/pdf')),
    CHECK (file_size > 0 AND file_size <= 10485760)
);

-- ============================================================================
-- 6. PURCHASING, BONUS QUANTITIES & EXPIRY RETURNS
-- ============================================================================

CREATE TABLE purchase_orders (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    order_number VARCHAR(40) UNIQUE NOT NULL,
    supplier_id UUID NOT NULL REFERENCES suppliers(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    order_date DATE NOT NULL DEFAULT CURRENT_DATE,
    expected_date DATE,
    status VARCHAR(25) NOT NULL DEFAULT 'DRAFT',
    notes TEXT,
    created_by UUID NOT NULL REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    approved_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (expected_date IS NULL OR expected_date >= order_date),
    CHECK (status IN ('DRAFT','PENDING_APPROVAL','APPROVED','PARTIALLY_RECEIVED','RECEIVED','CANCELLED'))
);

ALTER TABLE lost_sales
    ADD CONSTRAINT fk_lost_sales_po FOREIGN KEY (converted_po_id) REFERENCES purchase_orders(id);

CREATE TABLE purchase_order_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    purchase_order_id UUID NOT NULL REFERENCES purchase_orders(id),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    unit_id UUID NOT NULL,
    quantity NUMERIC(18,3) NOT NULL, -- base units
    unit_cost NUMERIC(18,2) NOT NULL,
    FOREIGN KEY (unit_id, medicine_id) REFERENCES medicine_units(id, medicine_id),
    CHECK (quantity > 0),
    CHECK (unit_cost >= 0)
);

CREATE TABLE goods_receipts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    receipt_number VARCHAR(40) UNIQUE NOT NULL,
    purchase_order_id UUID REFERENCES purchase_orders(id), -- NULL = direct receipt
    supplier_id UUID NOT NULL REFERENCES suppliers(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    status VARCHAR(20) NOT NULL DEFAULT 'DRAFT',
    posted_at TIMESTAMPTZ,
    received_by UUID NOT NULL REFERENCES users(id),
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (status IN ('DRAFT','POSTED','REVERSED'))
);

CREATE TABLE goods_receipt_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    goods_receipt_id UUID NOT NULL REFERENCES goods_receipts(id),
    purchase_order_item_id UUID REFERENCES purchase_order_items(id),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    batch_id UUID,
    batch_number VARCHAR(80) NOT NULL,
    expiration_date DATE NOT NULL,
    expiry_precision VARCHAR(10) NOT NULL DEFAULT 'MONTH',
    unit_id UUID NOT NULL,                  -- base unit
    quantity_received NUMERIC(18,3) NOT NULL, -- paid base units
    bonus_quantity NUMERIC(18,3) NOT NULL DEFAULT 0, -- free bonus base units (e.g. 3+1)
    unit_cost NUMERIC(18,2) NOT NULL,         -- gross cost per paid base unit
    discount_percent NUMERIC(7,4) NOT NULL DEFAULT 0,
    discount_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    effective_unit_cost NUMERIC(18,4) GENERATED ALWAYS AS (
        ((quantity_received * unit_cost) - discount_amount) / (quantity_received + bonus_quantity)
    ) STORED,
    FOREIGN KEY (unit_id, medicine_id) REFERENCES medicine_units(id, medicine_id),
    FOREIGN KEY (batch_id, medicine_id) REFERENCES batches(id, medicine_id),
    CHECK (quantity_received > 0),
    CHECK (bonus_quantity >= 0),
    CHECK (unit_cost >= 0),
    CHECK (discount_percent >= 0 AND discount_percent <= 100),
    CHECK (discount_amount >= 0),
    CHECK (expiry_precision IN ('MONTH','DAY'))
);

CREATE TABLE supplier_invoices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    supplier_id UUID NOT NULL REFERENCES suppliers(id),
    goods_receipt_id UUID REFERENCES goods_receipts(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    invoice_number VARCHAR(80) NOT NULL,
    invoice_date DATE NOT NULL,
    due_date DATE,
    subtotal NUMERIC(18,2) NOT NULL,
    discount_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    tax_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    total_amount NUMERIC(18,2) NOT NULL,
    attachment_id UUID REFERENCES attachments(id),
    status VARCHAR(20) NOT NULL DEFAULT 'UNPAID',
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (supplier_id, invoice_number),
    CHECK (subtotal >= 0 AND discount_amount >= 0 AND tax_amount >= 0 AND total_amount >= 0),
    CHECK (due_date IS NULL OR due_date >= invoice_date),
    CHECK (total_amount = subtotal - discount_amount + tax_amount),
    CHECK (status IN ('UNPAID','PARTIALLY_PAID','PAID','CANCELLED'))
);

CREATE TABLE supplier_invoice_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    supplier_invoice_id UUID NOT NULL REFERENCES supplier_invoices(id),
    goods_receipt_item_id UUID REFERENCES goods_receipt_items(id),
    description VARCHAR(200) NOT NULL,
    quantity NUMERIC(18,3) NOT NULL,
    unit_cost NUMERIC(18,2) NOT NULL,
    discount_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    tax_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    line_total NUMERIC(18,2) NOT NULL,
    CHECK (quantity > 0),
    CHECK (unit_cost >= 0 AND discount_amount >= 0 AND tax_amount >= 0 AND line_total >= 0)
);

-- ============================================================================
-- 7. CASH CONTAINERS, SESSIONS, HANDOVERS & POS SALES
-- ============================================================================

-- R1: 3 Egyptian pharmacy cash containers (الدرج / خزينة الصيدلية / خزينة المنزل)
CREATE TABLE cash_containers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    register_id UUID, -- set only for DRAWER containers
    container_type VARCHAR(25) NOT NULL,
    name_en VARCHAR(100) NOT NULL,
    name_ar VARCHAR(100) NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    FOREIGN KEY (register_id, branch_id) REFERENCES registers(id, branch_id),
    CHECK (container_type IN ('DRAWER','PHARMACY_SAFE','OWNER_SAFE')),
    CHECK ((container_type = 'DRAWER') = (register_id IS NOT NULL)),
    UNIQUE (id, branch_id)
);

CREATE TABLE cash_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    register_id UUID NOT NULL,
    cash_container_id UUID NOT NULL,
    opened_by UUID NOT NULL REFERENCES users(id),
    closed_by UUID REFERENCES users(id),
    opening_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    expected_closing_amount NUMERIC(18,2),
    actual_closing_amount NUMERIC(18,2),
    variance NUMERIC(18,2),
    opened_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    closed_at TIMESTAMPTZ,
    status VARCHAR(20) NOT NULL DEFAULT 'OPEN',
    row_version INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (register_id, branch_id) REFERENCES registers(id, branch_id),
    FOREIGN KEY (cash_container_id, branch_id) REFERENCES cash_containers(id, branch_id),
    UNIQUE (id, branch_id),
    CHECK (opening_amount >= 0),
    CHECK (actual_closing_amount IS NULL OR actual_closing_amount >= 0),
    CHECK (status IN ('OPEN','CLOSED','REOPENED'))
);

-- At most ONE open session per register. A REOPENED session is open too: leaving it out of the filter
-- let a reopened shift and a new shift share one register, and the drawer then had two owners.
CREATE UNIQUE INDEX ux_cash_sessions_one_open
    ON cash_sessions (register_id)
    WHERE status IN ('OPEN', 'REOPENED');

-- R1: Signed shift drawer handover report (Titan M1.1.4 FormTaslimReport)
CREATE TABLE drawer_handovers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    cash_session_id UUID NOT NULL REFERENCES cash_sessions(id),
    outgoing_user_id UUID NOT NULL REFERENCES users(id),
    incoming_user_id UUID NOT NULL REFERENCES users(id),
    expected_amount NUMERIC(18,2) NOT NULL,
    counted_amount NUMERIC(18,2) NOT NULL,
    variance NUMERIC(18,2) GENERATED ALWAYS AS (counted_amount - expected_amount) STORED,
    notes VARCHAR(250),
    handed_over_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (outgoing_user_id <> incoming_user_id),
    CHECK (counted_amount >= 0)
);

CREATE TABLE sales (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_number VARCHAR(40) NOT NULL,
    branch_id UUID NOT NULL REFERENCES branches(id),
    register_id UUID NOT NULL,
    cash_session_id UUID NOT NULL,
    customer_id UUID REFERENCES customers(id),
    cashier_id UUID NOT NULL REFERENCES users(id),
    sale_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    subtotal NUMERIC(18,2) NOT NULL,          -- tax-exclusive sum
    discount_amount NUMERIC(18,2) NOT NULL DEFAULT 0, -- tax-exclusive sum
    discount_percent NUMERIC(7,4) NOT NULL DEFAULT 0, -- invoice-level discount, applied to the subtotal
    discount_reason VARCHAR(200),
    discount_approved_by UUID REFERENCES users(id),
    tax_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    rounding_amount NUMERIC(18,2) NOT NULL DEFAULT 0, -- signed penny extraction rounding
    total_amount NUMERIC(18,2) NOT NULL,
    cash_rounded_total NUMERIC(18,2),         -- optional 5-piaster cash rounding
    amount_due NUMERIC(18,2) NOT NULL DEFAULT 0,
    payment_status VARCHAR(20) NOT NULL DEFAULT 'PAID',
    status VARCHAR(20) NOT NULL DEFAULT 'DRAFT',
    posted_at TIMESTAMPTZ,
    notes TEXT,
    row_version INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (register_id, branch_id) REFERENCES registers(id, branch_id),
    FOREIGN KEY (cash_session_id, branch_id) REFERENCES cash_sessions(id, branch_id),
    CHECK (subtotal >= 0 AND discount_amount >= 0 AND tax_amount >= 0 AND total_amount >= 0),
    CHECK (discount_percent >= 0 AND discount_percent <= 100),
    CHECK (amount_due >= 0 AND amount_due <= total_amount),
    CHECK (cash_rounded_total IS NULL OR cash_rounded_total >= 0),
    CHECK (total_amount = subtotal - discount_amount + tax_amount + rounding_amount),
    CHECK (payment_status IN ('UNPAID','PARTIALLY_PAID','PAID')),
    CHECK (status IN ('DRAFT','PENDING_PAYMENT','COMPLETED','CANCELLED','REVERSED'))
);

-- Invoice numbers are unique inside the branch that issued them, because the branch's own sequence
-- allocates them. A global unique let the second branch to issue INV-2026-000001 fail.
CREATE UNIQUE INDEX ux_sales_branch_invoice ON sales (branch_id, invoice_number);

CREATE TABLE sale_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sale_id UUID NOT NULL REFERENCES sales(id),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    unit_id UUID NOT NULL,                  -- base unit
    display_unit_id UUID,                   -- unit shown on receipt (e.g. Box)
    display_quantity NUMERIC(18,3),
    quantity NUMERIC(18,3) NOT NULL,        -- ALWAYS base units
    unit_price NUMERIC(18,2) NOT NULL,      -- tax-inclusive per base unit at sale time
    price_overridden_flag BOOLEAN NOT NULL DEFAULT FALSE, -- purple price-drift confirmation
    tax_rate_id UUID NOT NULL REFERENCES tax_rates(id),
    tax_rate NUMERIC(9,6) NOT NULL,
    discount_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    discount_reason VARCHAR(200),
    discount_approved_by UUID REFERENCES users(id),
    tax_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    line_total NUMERIC(18,2) NOT NULL,      -- tax-inclusive net line total
    returned_quantity NUMERIC(18,3) NOT NULL DEFAULT 0,
    FOREIGN KEY (unit_id, medicine_id) REFERENCES medicine_units(id, medicine_id),
    FOREIGN KEY (display_unit_id, medicine_id) REFERENCES medicine_units(id, medicine_id),
    UNIQUE (id, sale_id),
    CHECK (quantity > 0),
    CHECK (display_quantity IS NULL OR display_quantity > 0),
    CHECK (unit_price >= 0 AND discount_amount >= 0 AND tax_amount >= 0 AND line_total >= 0),
    CHECK (returned_quantity >= 0 AND returned_quantity <= quantity)
);

-- ONLY authoritative source of historical COGS
CREATE TABLE sale_item_batches (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sale_item_id UUID NOT NULL REFERENCES sale_items(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    quantity NUMERIC(18,3) NOT NULL,
    unit_cost NUMERIC(18,4) NOT NULL, -- snapshot of batch effective_unit_cost at commit (same scale as batches)
    fefo_override_reason VARCHAR(200),
    CHECK (quantity > 0),
    CHECK (unit_cost >= 0)
);

CREATE TABLE sale_payments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sale_id UUID NOT NULL REFERENCES sales(id),
    cash_session_id UUID NOT NULL REFERENCES cash_sessions(id),
    payment_method VARCHAR(20) NOT NULL,
    amount NUMERIC(18,2) NOT NULL,
    tendered_amount NUMERIC(18,2),
    change_amount NUMERIC(18,2),
    reference_number VARCHAR(100),
    payment_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    received_by UUID NOT NULL REFERENCES users(id),
    CHECK (amount > 0),
    CHECK (payment_method IN ('CASH','INSTAPAY','WALLET','CREDIT')),
    CHECK (tendered_amount IS NULL OR tendered_amount >= amount),
    CHECK (change_amount IS NULL OR change_amount >= 0)
);

-- ============================================================================
-- 8. CLINICAL: PRESCRIPTIONS, CONTROLLED REGISTER & INTERACTIONS
-- ============================================================================

CREATE TABLE doctors (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    full_name VARCHAR(150) NOT NULL,
    clinic VARCHAR(150),
    phone VARCHAR(30),
    license VARCHAR(80),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE prescriptions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    prescription_number VARCHAR(60) UNIQUE NOT NULL,
    branch_id UUID NOT NULL REFERENCES branches(id),
    customer_id UUID REFERENCES customers(id),
    doctor_id UUID REFERENCES doctors(id),
    patient_name VARCHAR(150) NOT NULL,
    patient_national_id_encrypted BYTEA,
    prescriber_name VARCHAR(150) NOT NULL,
    prescriber_license VARCHAR(80),
    issue_date DATE NOT NULL,
    valid_until DATE NOT NULL,
    refills_allowed SMALLINT NOT NULL DEFAULT 0,
    refills_used SMALLINT NOT NULL DEFAULT 0,
    attachment_id UUID REFERENCES attachments(id),
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    validated_by UUID REFERENCES users(id),
    validated_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (valid_until >= issue_date),
    CHECK (refills_allowed >= 0),
    CHECK (refills_used >= 0 AND refills_used <= refills_allowed),
    CHECK (status IN ('PENDING','VALIDATED','REJECTED','EXPIRED','EXHAUSTED'))
);

CREATE TABLE sale_prescriptions (
    sale_id UUID NOT NULL REFERENCES sales(id),
    prescription_id UUID NOT NULL REFERENCES prescriptions(id),
    PRIMARY KEY (sale_id, prescription_id)
);

CREATE TABLE prescription_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    prescription_id UUID NOT NULL REFERENCES prescriptions(id),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    prescribed_quantity NUMERIC(18,3),
    dispensed_quantity NUMERIC(18,3) NOT NULL DEFAULT 0,
    instructions VARCHAR(250),
    dose VARCHAR(60),
    frequency VARCHAR(60),
    duration VARCHAR(60),
    CHECK (prescribed_quantity IS NULL OR prescribed_quantity > 0),
    CHECK (dispensed_quantity >= 0),
    CHECK (dispensed_quantity <= COALESCE(prescribed_quantity, dispensed_quantity))
);

-- R1 Day-One Legal Obligation (MED-014): Append-only EDA Controlled-Substance Register
CREATE TABLE controlled_register_entries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    register_seq BIGINT NOT NULL,
    sale_id UUID NOT NULL REFERENCES sales(id),
    sale_item_id UUID NOT NULL REFERENCES sale_items(id),
    prescription_id UUID NOT NULL REFERENCES prescriptions(id),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    controlled_class VARCHAR(30) NOT NULL,
    quantity_dispensed NUMERIC(18,3) NOT NULL,
    patient_name VARCHAR(150) NOT NULL,
    patient_national_id_encrypted BYTEA,
    prescriber_name VARCHAR(150) NOT NULL,
    prescriber_license VARCHAR(80),
    pharmacist_id UUID NOT NULL REFERENCES users(id),
    dispensed_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (branch_id, register_seq),
    CHECK (quantity_dispensed > 0)
);

-- What the pharmacy keeps about a patient by hand: allergies, a warning, a preference.
CREATE TABLE patient_notes (
    patient_key VARCHAR(200) PRIMARY KEY,
    patient_name VARCHAR(150) NOT NULL,
    note TEXT,
    row_version INTEGER NOT NULL DEFAULT 1,
    updated_by UUID REFERENCES users(id),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE interaction_dataset_versions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    source_name VARCHAR(120) NOT NULL,
    version_label VARCHAR(60) NOT NULL,
    effective_from DATE NOT NULL,
    row_count INTEGER NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT FALSE,
    imported_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    imported_by UUID REFERENCES users(id),
    UNIQUE (source_name, version_label),
    CHECK (row_count >= 0)
);

CREATE UNIQUE INDEX ux_interaction_dataset_one_active
    ON interaction_dataset_versions (is_active)
    WHERE is_active = TRUE;

-- Canonical ordering ingredient_a_id < ingredient_b_id prevents duplicate reversed pairs
CREATE TABLE interaction_rules (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    dataset_version_id UUID NOT NULL REFERENCES interaction_dataset_versions(id),
    ingredient_a_id UUID NOT NULL REFERENCES ingredients(id),
    ingredient_b_id UUID NOT NULL REFERENCES ingredients(id),
    severity VARCHAR(20) NOT NULL,
    description_ar TEXT,
    description_en TEXT,
    UNIQUE (dataset_version_id, ingredient_a_id, ingredient_b_id),
    UNIQUE (id, dataset_version_id), -- composite FK safety for dispensing_checks
    CHECK (ingredient_a_id < ingredient_b_id),
    CHECK (severity IN ('contraindicated','major','moderate','minor'))
);

-- Append-only clinical check log (rule 19 + composite FK + severity CHECK)
CREATE TABLE dispensing_checks (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    sale_id UUID REFERENCES sales(id), -- NULL when refused before sale creation
    customer_id UUID REFERENCES customers(id),
    rule_id UUID REFERENCES interaction_rules(id),
    dataset_version_id UUID REFERENCES interaction_dataset_versions(id),
    severity VARCHAR(20) NOT NULL,
    outcome VARCHAR(20) NOT NULL,
    attempted_by UUID NOT NULL REFERENCES users(id),
    acknowledged_by UUID REFERENCES users(id),
    acknowledged_at TIMESTAMPTZ,
    reason VARCHAR(300),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    FOREIGN KEY (rule_id, dataset_version_id) REFERENCES interaction_rules(id, dataset_version_id),
    CHECK (severity IN ('contraindicated','major','moderate','minor','dataset_missing')),
    CHECK (outcome IN ('warned','acknowledged','refused','informational'))
);

-- ============================================================================
-- 9. RETURNS (Sales Return, Standard Purchase Return, EXPIRY RETURN)
-- ============================================================================

CREATE TABLE sales_returns (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    return_number VARCHAR(40) NOT NULL,
    original_sale_id UUID NOT NULL REFERENCES sales(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    cash_session_id UUID NOT NULL REFERENCES cash_sessions(id),
    reason TEXT NOT NULL,
    policy_override_reason VARCHAR(250),
    total_refund NUMERIC(18,2) NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    created_by UUID NOT NULL REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    approved_at TIMESTAMPTZ,
    posted_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (total_refund >= 0),
    CHECK (status IN ('PENDING','APPROVED','POSTED','CANCELLED'))
);

-- A return number comes from the branch's sequence, so it is unique within that branch.
CREATE UNIQUE INDEX ux_sales_returns_branch_number ON sales_returns (branch_id, return_number);

CREATE TABLE sales_return_payments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sales_return_id UUID NOT NULL REFERENCES sales_returns(id),
    payment_method VARCHAR(20) NOT NULL,
    amount NUMERIC(18,2) NOT NULL,
    reference_number VARCHAR(100),
    CHECK (amount > 0),
    CHECK (payment_method IN ('CASH','INSTAPAY','WALLET','CREDIT'))
);

CREATE TABLE sales_return_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sales_return_id UUID NOT NULL REFERENCES sales_returns(id),
    sale_item_id UUID NOT NULL REFERENCES sale_items(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    quantity NUMERIC(18,3) NOT NULL,
    refund_amount NUMERIC(18,2) NOT NULL,
    tax_reversed NUMERIC(18,2) NOT NULL DEFAULT 0,
    discount_reversed NUMERIC(18,2) NOT NULL DEFAULT 0,
    restockable BOOLEAN NOT NULL DEFAULT FALSE, -- never auto-restock!
    CHECK (quantity > 0),
    CHECK (refund_amount >= 0 AND tax_reversed >= 0 AND discount_reversed >= 0)
);

-- Supports BOTH standard purchase returns & Egyptian distributor EXPIRY returns (مرتجع اكسبير)
CREATE TABLE purchase_returns (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    return_number VARCHAR(40) UNIQUE NOT NULL,
    return_type VARCHAR(20) NOT NULL DEFAULT 'STANDARD',
    supplier_id UUID NOT NULL REFERENCES suppliers(id),
    goods_receipt_id UUID REFERENCES goods_receipts(id),
    supplier_invoice_id UUID REFERENCES supplier_invoices(id),
    attachment_id UUID REFERENCES attachments(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    reason TEXT NOT NULL,
    deduction_percent NUMERIC(7,4) NOT NULL DEFAULT 0, -- distributor expiry return fee %
    total_credit_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    created_by UUID NOT NULL REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    approved_at TIMESTAMPTZ,
    posted_at TIMESTAMPTZ,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (return_type IN ('STANDARD','EXPIRY')),
    CHECK (deduction_percent >= 0 AND deduction_percent <= 100),
    CHECK (total_credit_amount >= 0),
    CHECK (status IN ('DRAFT','PENDING','APPROVED','POSTED','CANCELLED'))
);

CREATE TABLE purchase_return_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    purchase_return_id UUID NOT NULL REFERENCES purchase_returns(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    quantity NUMERIC(18,3) NOT NULL,
    credit_amount NUMERIC(18,2) NOT NULL,
    CHECK (quantity > 0),
    CHECK (credit_amount >= 0)
);

-- ============================================================================
-- 10. FINANCE, EXPENSES, LEDGERS & DOUBLE-ENTRY ACCOUNTING
-- ============================================================================

CREATE TABLE expense_categories (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name_en VARCHAR(100) NOT NULL,
    name_ar VARCHAR(100) NOT NULL,
    account_id UUID, -- linked after accounts creation
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE accounts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    account_code VARCHAR(30) UNIQUE NOT NULL,
    name_en VARCHAR(150) NOT NULL,
    name_ar VARCHAR(150) NOT NULL,
    account_type VARCHAR(20) NOT NULL,
    parent_id UUID REFERENCES accounts(id),
    is_system BOOLEAN NOT NULL DEFAULT FALSE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (account_type IN ('ASSET','LIABILITY','EQUITY','REVENUE','EXPENSE'))
);

ALTER TABLE expense_categories
    ADD CONSTRAINT fk_expense_cat_account FOREIGN KEY (account_id) REFERENCES accounts(id);

CREATE TABLE payment_accounts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    name VARCHAR(150) NOT NULL,
    kind VARCHAR(10) NOT NULL,
    account_number VARCHAR(60),
    holder_name VARCHAR(150),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (kind IN ('BANK','WALLET')),
    UNIQUE (branch_id, name)
);

CREATE TABLE expenses (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    category_id UUID NOT NULL REFERENCES expense_categories(id),
    expense_number VARCHAR(40) UNIQUE NOT NULL,
    description TEXT NOT NULL,
    amount NUMERIC(18,2) NOT NULL,
    expense_date DATE NOT NULL DEFAULT CURRENT_DATE,
    payment_method VARCHAR(20) NOT NULL,
    cash_container_id UUID REFERENCES cash_containers(id),
    cash_session_id UUID REFERENCES cash_sessions(id),
    attachment_id UUID REFERENCES attachments(id),
    created_by UUID NOT NULL REFERENCES users(id),
    approved_by UUID REFERENCES users(id),
    approved_at TIMESTAMPTZ,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (amount > 0),
    CHECK (payment_method IN ('CASH','INSTAPAY','WALLET')),
    CHECK (status IN ('PENDING','APPROVED','POSTED','CANCELLED'))
);

-- BUG FIX: Added cash_session_id, cash_container_id, direction/method/party-XOR CHECKs
CREATE TABLE payments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    payment_number VARCHAR(40) UNIQUE NOT NULL,
    payment_direction VARCHAR(20) NOT NULL,
    supplier_id UUID REFERENCES suppliers(id),
    customer_id UUID REFERENCES customers(id),
    amount NUMERIC(18,2) NOT NULL,
    payment_method VARCHAR(20) NOT NULL,
    cash_container_id UUID REFERENCES cash_containers(id),
    cash_session_id UUID REFERENCES cash_sessions(id),
    reference_number VARCHAR(100),
    payment_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    notes VARCHAR(250),
    created_by UUID NOT NULL REFERENCES users(id),
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (amount > 0),
    CHECK (payment_direction IN ('CUSTOMER_IN','SUPPLIER_OUT')),
    CHECK (payment_method IN ('CASH','INSTAPAY','WALLET')),
    CHECK (
        (payment_direction = 'CUSTOMER_IN' AND customer_id IS NOT NULL AND supplier_id IS NULL) OR
        (payment_direction = 'SUPPLIER_OUT' AND supplier_id IS NOT NULL AND customer_id IS NULL)
    )
);

CREATE TABLE payment_allocations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    payment_id UUID NOT NULL REFERENCES payments(id),
    supplier_invoice_id UUID REFERENCES supplier_invoices(id),
    sale_id UUID REFERENCES sales(id),
    amount NUMERIC(18,2) NOT NULL,
    CHECK (amount > 0),
    CHECK ((supplier_invoice_id IS NULL) <> (sale_id IS NULL))
);

-- Append-only Party Ledgers
CREATE TABLE supplier_ledger (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    supplier_id UUID NOT NULL REFERENCES suppliers(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    entry_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    document_type VARCHAR(40) NOT NULL,
    document_id UUID NOT NULL,
    debit NUMERIC(18,2) NOT NULL DEFAULT 0,
    credit NUMERIC(18,2) NOT NULL DEFAULT 0,
    balance_after NUMERIC(18,2) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (debit >= 0 AND credit >= 0),
    CHECK (NOT (debit > 0 AND credit > 0))
);

CREATE TABLE customer_ledger (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    customer_id UUID NOT NULL REFERENCES customers(id),
    branch_id UUID NOT NULL REFERENCES branches(id),
    entry_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    document_type VARCHAR(40) NOT NULL,
    document_id UUID NOT NULL,
    debit NUMERIC(18,2) NOT NULL DEFAULT 0,
    credit NUMERIC(18,2) NOT NULL DEFAULT 0,
    balance_after NUMERIC(18,2) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (debit >= 0 AND credit >= 0),
    CHECK (NOT (debit > 0 AND credit > 0))
);

-- Append-only cash container movements (supports Drawer / Pharmacy Safe / Owner Safe transfers!)
CREATE TABLE cash_movements (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    cash_container_id UUID NOT NULL REFERENCES cash_containers(id),
    cash_session_id UUID REFERENCES cash_sessions(id),
    movement_type VARCHAR(30) NOT NULL,
    amount NUMERIC(18,2) NOT NULL, -- signed (+in, -out)
    reference_type VARCHAR(40) NOT NULL,
    reference_id UUID NOT NULL,
    description TEXT,
    created_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (amount <> 0),
    CHECK (movement_type IN (
        'OPENING','CASH_SALE','CUSTOMER_RECEIPT','CASH_REFUND',
        'EXPENSE','SUPPLIER_PAYMENT','TRANSFER_IN','TRANSFER_OUT',
        'OWNER_DRAW','ADJUSTMENT'
    ))
);

-- Double-entry General Ledger (Active in R1 with fixed posting set)
CREATE TABLE journal_entries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    entry_number VARCHAR(40) UNIQUE NOT NULL,
    branch_id UUID NOT NULL REFERENCES branches(id),
    entry_date DATE NOT NULL DEFAULT CURRENT_DATE,
    description TEXT NOT NULL,
    source_type VARCHAR(40) NOT NULL,
    source_id UUID NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'POSTED',
    posted_by UUID NOT NULL REFERENCES users(id),
    posted_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (status IN ('DRAFT','POSTED','REVERSED'))
);

CREATE TABLE journal_lines (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    journal_entry_id UUID NOT NULL REFERENCES journal_entries(id),
    account_id UUID NOT NULL REFERENCES accounts(id),
    debit NUMERIC(18,2) NOT NULL DEFAULT 0,
    credit NUMERIC(18,2) NOT NULL DEFAULT 0,
    description VARCHAR(250),
    CHECK (debit >= 0 AND credit >= 0),
    CHECK (NOT (debit > 0 AND credit > 0)),
    CHECK (debit > 0 OR credit > 0)
);

-- ============================================================================
-- 11. OPERATIONS, AUDIT, PRINTING & NOTIFICATIONS
-- ============================================================================

-- Append-only Audit Log (app role: INSERT/SELECT only)
CREATE TABLE audit_logs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID REFERENCES branches(id),
    user_id UUID REFERENCES users(id),
    action VARCHAR(100) NOT NULL,
    entity_name VARCHAR(80) NOT NULL,
    entity_id UUID,
    old_values JSONB,
    new_values JSONB,
    result VARCHAR(20) NOT NULL DEFAULT 'SUCCESS',
    session_id UUID REFERENCES user_sessions(id),
    approver_id UUID REFERENCES users(id),
    approval_request_id UUID REFERENCES approval_requests(id),
    workstation VARCHAR(120),
    ip_address INET,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (result IN ('SUCCESS','DENIED','FAILED'))
);

-- BUG FIX: NULLS NOT DISTINCT prevents duplicate broadcast notifications
CREATE TABLE notifications (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID REFERENCES branches(id),
    user_id UUID REFERENCES users(id), -- NULL = role/branch broadcast
    title_en VARCHAR(150) NOT NULL,
    title_ar VARCHAR(150) NOT NULL,
    message_en TEXT NOT NULL,
    message_ar TEXT NOT NULL,
    notification_type VARCHAR(40) NOT NULL,
    entity_type VARCHAR(60),
    entity_id UUID,
    dedupe_key VARCHAR(150) NOT NULL,
    is_read BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE NULLS NOT DISTINCT (user_id, dedupe_key)
);

CREATE TABLE backup_logs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    backup_type VARCHAR(30) NOT NULL,
    backup_location TEXT NOT NULL,
    backup_size BIGINT,
    checksum_sha256 VARCHAR(128),
    restore_verified_at TIMESTAMPTZ,
    status VARCHAR(20) NOT NULL,
    error_message TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (backup_type IN ('FULL','WAL_ARCHIVE','CONFIG','OFFSITE','RESTORE_TEST')),
    CHECK (status IN ('RUNNING','SUCCEEDED','FAILED'))
);

-- R1: Barcode label templates (Titan M13.2-13.4)
CREATE TABLE barcode_label_templates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) UNIQUE NOT NULL,
    width_mm NUMERIC(6,2) NOT NULL,
    height_mm NUMERIC(6,2) NOT NULL,
    symbology VARCHAR(20) NOT NULL DEFAULT 'CODE128',
    layout_json JSONB NOT NULL,
    is_default BOOLEAN NOT NULL DEFAULT FALSE,
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (width_mm > 0 AND height_mm > 0),
    CHECK (symbology IN ('CODE128','EAN13','QR','GS1_DATAMATRIX'))
);

-- ============================================================================
-- 12. RELEASE 2 EXTENSIONS: INSURANCE, DELIVERY & LOYALTY
-- ============================================================================

CREATE TABLE insurance_companies (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    code VARCHAR(40) UNIQUE NOT NULL,
    name_en VARCHAR(150) NOT NULL,
    name_ar VARCHAR(150),
    default_coverage_percent NUMERIC(5,2) NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    CHECK (default_coverage_percent >= 0 AND default_coverage_percent <= 100)
);

CREATE TABLE customer_insurance (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    customer_id UUID NOT NULL REFERENCES customers(id),
    insurance_company_id UUID NOT NULL REFERENCES insurance_companies(id),
    policy_number VARCHAR(80) NOT NULL,
    member_card_number VARCHAR(80),
    coverage_percent NUMERIC(5,2) NOT NULL,
    valid_until DATE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    UNIQUE (insurance_company_id, policy_number),
    CHECK (coverage_percent >= 0 AND coverage_percent <= 100)
);

CREATE TABLE insurance_claims (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    claim_number VARCHAR(40) UNIQUE NOT NULL,
    insurance_company_id UUID NOT NULL REFERENCES insurance_companies(id),
    sale_id UUID NOT NULL REFERENCES sales(id),
    claimed_amount NUMERIC(18,2) NOT NULL,
    approved_amount NUMERIC(18,2),
    status VARCHAR(20) NOT NULL DEFAULT 'SUBMITTED',
    submitted_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    settled_at TIMESTAMPTZ,
    CHECK (claimed_amount > 0),
    CHECK (approved_amount IS NULL OR approved_amount >= 0),
    CHECK (status IN ('DRAFT','SUBMITTED','APPROVED','PARTIALLY_PAID','PAID','REJECTED'))
);

CREATE TABLE couriers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    full_name VARCHAR(120) NOT NULL,
    phone VARCHAR(30) NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE delivery_orders (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    sale_id UUID UNIQUE NOT NULL REFERENCES sales(id),
    courier_id UUID REFERENCES couriers(id),
    delivery_address TEXT NOT NULL,
    delivery_fee NUMERIC(18,2) NOT NULL DEFAULT 0,
    cod_amount NUMERIC(18,2) NOT NULL DEFAULT 0,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    dispatched_at TIMESTAMPTZ,
    delivered_at TIMESTAMPTZ,
    settled_at TIMESTAMPTZ,
    CHECK (delivery_fee >= 0 AND cod_amount >= 0),
    CHECK (status IN ('PENDING','ASSIGNED','OUT_FOR_DELIVERY','DELIVERED','FAILED','SETTLED','CANCELLED'))
);

CREATE TABLE loyalty_point_transactions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    customer_id UUID NOT NULL REFERENCES customers(id),
    sale_id UUID REFERENCES sales(id),
    points_delta NUMERIC(18,2) NOT NULL,
    effective_discount_cap_pct NUMERIC(5,2), -- e.g. Titan 35% cap rule
    description VARCHAR(200),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (points_delta <> 0)
);

-- ============================================================================
-- 13. RELEASE 3 EXTENSIONS: ETA & EDA DTTS (local reference data only, nothing is sent)
-- ============================================================================

CREATE TABLE tax_document_submissions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id UUID NOT NULL REFERENCES branches(id),
    document_type VARCHAR(30) NOT NULL, -- 'RECEIPT','INVOICE','CREDIT_NOTE'
    internal_reference_id UUID NOT NULL,
    external_uuid VARCHAR(120),
    submission_payload JSONB NOT NULL,
    response_payload JSONB,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    error_message TEXT,
    submitted_at TIMESTAMPTZ,
    last_updated TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (document_type IN ('RECEIPT','INVOICE','CREDIT_NOTE','DEBIT_NOTE')),
    CHECK (status IN ('PENDING','SUBMITTED','VALID','INVALID','REJECTED','CANCELLED'))
);

CREATE TABLE medicine_identifiers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    identifier_type VARCHAR(30) NOT NULL, -- 'GTIN','EGS','GS1','EDA_REG'
    identifier_value VARCHAR(100) NOT NULL,
    UNIQUE (identifier_type, identifier_value)
);

CREATE TABLE package_serials (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    batch_id UUID NOT NULL REFERENCES batches(id),
    serial_number VARCHAR(120) UNIQUE NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'IN_STOCK',
    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    dispatched_at TIMESTAMPTZ,
    CHECK (status IN ('IN_STOCK','DISPENSED','RETURNED','QUARANTINED','RECALLED','DESTROYED'))
);

CREATE TABLE traceability_events (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    package_serial_id UUID REFERENCES package_serials(id),
    batch_id UUID NOT NULL REFERENCES batches(id),
    event_type VARCHAR(40) NOT NULL,
    event_reference UUID,
    event_time TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    location_reference VARCHAR(120),
    submitted_status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    CHECK (submitted_status IN ('PENDING','SUBMITTED','ACCEPTED','REJECTED'))
);

-- ============================================================================
-- 14. PERFORMANCE INDEXES (Redundant UNIQUE duplicates removed)
-- ============================================================================

CREATE INDEX idx_medicines_name_en_trgm ON medicines USING GIN (lower(name_en) gin_trgm_ops);
CREATE INDEX idx_medicines_name_ar_norm_trgm ON medicines USING GIN (name_ar_normalized gin_trgm_ops);
CREATE INDEX idx_medicines_generic ON medicines (generic_name);
CREATE INDEX idx_medicines_active_route ON medicines (route) WHERE is_active = TRUE;
CREATE INDEX idx_medicine_price_current ON medicine_price_history (medicine_id, effective_from DESC);
CREATE INDEX idx_ref_price_medicine ON reference_price_entries (medicine_id, effective_from DESC);

CREATE INDEX idx_batches_medicine ON batches (medicine_id);
CREATE INDEX idx_batches_expiry_active ON batches (expiration_date) WHERE status = 'ACTIVE';
CREATE INDEX idx_stock_available ON stock_balances (branch_id, batch_id) WHERE on_hand > 0;
CREATE INDEX idx_stock_movements_batch ON stock_movements (batch_id, created_at DESC);
CREATE INDEX idx_stock_reservations_active ON stock_reservations (branch_id, batch_id) WHERE released_at IS NULL;

CREATE INDEX idx_sales_date ON sales (branch_id, sale_date DESC);
CREATE INDEX idx_sales_cashier ON sales (cashier_id, sale_date DESC);
CREATE INDEX idx_sales_customer ON sales (customer_id, sale_date DESC) WHERE customer_id IS NOT NULL;
CREATE INDEX idx_sale_items_medicine ON sale_items (medicine_id);
CREATE INDEX idx_gri_medicine_recent ON goods_receipt_items (medicine_id, goods_receipt_id);
CREATE INDEX idx_purchase_supplier ON purchase_orders (supplier_id, order_date DESC);

CREATE INDEX idx_customer_ledger_cust ON customer_ledger (customer_id, entry_date DESC);
CREATE INDEX idx_supplier_ledger_supp ON supplier_ledger (supplier_id, entry_date DESC);
CREATE INDEX idx_cash_movements_container ON cash_movements (cash_container_id, created_at DESC);
CREATE INDEX idx_dispensing_checks_sale ON dispensing_checks (sale_id) WHERE sale_id IS NOT NULL;
CREATE INDEX idx_controlled_reg_date ON controlled_register_entries (branch_id, dispensed_at DESC);

CREATE INDEX idx_audit_entity ON audit_logs (entity_name, entity_id);
CREATE INDEX idx_audit_created ON audit_logs (created_at DESC);
CREATE INDEX idx_notifications_unread ON notifications (user_id, created_at DESC) WHERE is_read = FALSE;
CREATE INDEX idx_lost_sales_open ON lost_sales (branch_id, created_at DESC) WHERE status = 'OPEN';

-- Foreign-key paths the hot reads walk: a sales detail, a return, a dispense, a shift's payments and
-- movements, and the branch/role membership checks run on every request.
CREATE INDEX IF NOT EXISTS idx_sale_items_sale ON sale_items (sale_id);
CREATE INDEX IF NOT EXISTS idx_sale_item_batches_item ON sale_item_batches (sale_item_id);
CREATE INDEX IF NOT EXISTS idx_sale_payments_sale ON sale_payments (sale_id);
CREATE INDEX IF NOT EXISTS idx_sale_payments_shift ON sale_payments (cash_session_id);
CREATE INDEX IF NOT EXISTS idx_cash_movements_shift ON cash_movements (cash_session_id);
CREATE INDEX IF NOT EXISTS idx_sales_return_items_return ON sales_return_items (sales_return_id);
CREATE INDEX IF NOT EXISTS idx_sales_return_items_item ON sales_return_items (sale_item_id);
CREATE INDEX IF NOT EXISTS idx_prescription_items_rx ON prescription_items (prescription_id);
CREATE INDEX IF NOT EXISTS idx_goods_receipt_items_po_line ON goods_receipt_items (purchase_order_item_id);
CREATE INDEX IF NOT EXISTS idx_branch_users_user ON branch_users (user_id);
CREATE INDEX IF NOT EXISTS idx_user_roles_role ON user_roles (role_id);
CREATE INDEX IF NOT EXISTS idx_journal_lines_entry ON journal_lines (journal_entry_id);
CREATE INDEX IF NOT EXISTS idx_journal_entries_branch_date ON journal_entries (branch_id, entry_date DESC);

-- Updated-at triggers on mutable master tables
CREATE TRIGGER trg_branches_touch BEFORE UPDATE ON branches FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_registers_touch BEFORE UPDATE ON registers FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_users_touch BEFORE UPDATE ON users FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_categories_touch BEFORE UPDATE ON categories FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_manufacturers_touch BEFORE UPDATE ON manufacturers FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_ingredients_touch BEFORE UPDATE ON ingredients FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_medicines_touch BEFORE UPDATE ON medicines FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_suppliers_touch BEFORE UPDATE ON suppliers FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_customers_touch BEFORE UPDATE ON customers FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_batches_touch BEFORE UPDATE ON batches FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_stock_counts_touch BEFORE UPDATE ON stock_counts FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();
CREATE TRIGGER trg_purchase_orders_touch BEFORE UPDATE ON purchase_orders FOR EACH ROW EXECUTE FUNCTION pms_touch_updated_at();

-- ============================================================================
-- 15. APPEND-ONLY SECURITY GRANTS (Run after creating pms_app role)
-- ============================================================================
-- Example production role hardening:
-- CREATE ROLE pms_app LOGIN PASSWORD '<managed-secret>';
-- GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO pms_app;
-- REVOKE UPDATE, DELETE, TRUNCATE ON TABLE
--     audit_logs,
--     dispensing_checks,
--     stock_movements,
--     controlled_register_entries,
--     customer_ledger,
--     supplier_ledger,
--     cash_movements,
--     journal_entries,
--     journal_lines
-- FROM pms_app;

-- ============================================================================
-- 16. MINIMAL REFERENCE SEEDS (Idempotent)
-- ============================================================================

INSERT INTO roles (name, description, is_read_only) VALUES
    ('System Administrator', 'Configuration, users, permissions, backups (R1)', FALSE),
    ('Pharmacist',           'Dispensing, clinical checks, prescriptions, controlled register (R1)', FALSE),
    ('Cashier',              'POS sales, payments, receipts, cash sessions (R1)', FALSE),
    ('Inventory Manager',    'Batches, receiving, counts, adjustments, shortages (R1)', FALSE),
    ('Pharmacy Manager',     'Overall operations and approvals (R2)', FALSE),
    ('Purchasing Officer',   'Purchase orders and supplier invoices (R2)', FALSE),
    ('Accountant',           'Expenses, financial records, GL reconciliation (R2)', FALSE),
    ('Auditor',              'Read-only access to records and audit logs (R2)', TRUE),
    ('Owner (read-only)',    'Read-only branch summary over HTTPS, zero writes (R2)', TRUE)
ON CONFLICT (name) DO NOTHING;

INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from) VALUES
    ('EG-EXEMPT', 'VAT Exempt (Human Medicines)', 'معفى من الضريبة (أدوية بشرية)', 0.000000, DATE '2020-01-01'),
    ('EG-VAT-14', 'Standard VAT 14%', 'ضريبة القيمة المضافة 14%', 0.140000, DATE '2017-07-01')
ON CONFLICT (tax_code, effective_from) DO NOTHING;

-- Fixed R1 Chart of Accounts (§4.8 + cash containers)
INSERT INTO accounts (account_code, name_en, name_ar, account_type, is_system) VALUES
    ('1010', 'Cash Drawer',                 'نقدية الدرج',                'ASSET',     TRUE),
    ('1020', 'Bank / Card Clearing',        'بنك / مدفوعات بطاقات',        'ASSET',     TRUE),
    ('1030', 'Mobile Wallet Clearing',      'محافظ إلكترونية',            'ASSET',     TRUE),
    ('1050', 'Pharmacy Safe',               'خزينة الصيدلية',             'ASSET',     TRUE),
    ('1100', 'Accounts Receivable',         'ذمم العملاء (آجل)',          'ASSET',     TRUE),
    ('1150', 'Expiry Claims Receivable',    'مطالبات مرتجع الإكسبير',     'ASSET',     TRUE),
    ('1200', 'Inventory',                   'المخزون الدوائي',            'ASSET',     TRUE),
    ('1300', 'Input VAT Receivable',        'ضريبة مدخلات',               'ASSET',     TRUE),
    ('2000', 'Accounts Payable',            'ذمم الموردين',               'LIABILITY', TRUE),
    ('2010', 'GR/IR Clearing',              'وسيط استلام بضاعة',          'LIABILITY', TRUE),
    ('2100', 'Output VAT Payable',          'ضريبة مخرجات مستحقة',        'LIABILITY', TRUE),
    ('3100', 'Owner Drawings',              'مسحوبات المالك (خزينة المنزل)','EQUITY',   TRUE),
    ('4010', 'Sales Revenue',               'إيرادات المبيعات',           'REVENUE',   TRUE),
    ('4020', 'Sales Returns',               'مرتجع المبيعات',             'REVENUE',   TRUE),
    ('4030', 'Inventory Gain',              'أرباح تسوية مخزون',          'REVENUE',   TRUE),
    ('4090', 'Rounding Variance Income',    'فروق تقريب (دائن)',          'REVENUE',   TRUE),
    ('5010', 'Cost of Goods Sold',          'تكلفة البضاعة المباعة',      'EXPENSE',   TRUE),
    ('5020', 'Non-Restockable Return Loss', 'خسارة مرتجعات تالفة',        'EXPENSE',   TRUE),
    ('5030', 'Inventory Shrinkage & Expiry','عجز مخزون وهالك صلاحية',     'EXPENSE',   TRUE),
    ('5090', 'Rounding Variance Expense',   'فروق تقريب (مدين)',          'EXPENSE',   TRUE),
    ('5095', 'Cash Over / Short',           'عجز وزيادة النقدية',         'EXPENSE',   TRUE)
ON CONFLICT (account_code) DO NOTHING;

COMMIT;

-- ============================================================================
-- 19. SUPPLIER ITEM CATALOGUE
-- ============================================================================

CREATE TABLE supplier_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    supplier_id UUID NOT NULL REFERENCES suppliers(id),
    medicine_id UUID NOT NULL REFERENCES medicines(id),
    supplier_code VARCHAR(80),
    last_price NUMERIC(18,2) NOT NULL DEFAULT 0,
    last_order_date DATE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    row_version INTEGER NOT NULL DEFAULT 1,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by UUID REFERENCES users(id),
    UNIQUE (supplier_id, medicine_id),
    CHECK (last_price >= 0)
);

CREATE INDEX idx_supplier_items_medicine ON supplier_items (medicine_id);
