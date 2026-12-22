-- Applied after 02_Database_Schema_PostgreSQL.sql, on a database that already exists.
-- Safe to run more than once: every statement adds a column only when it is missing, and nothing is dropped.
--
-- Why: the purchase invoice the owner types carries more than the goods. It carries what he actually handed
-- the distributor (cash), the real purchase price he negotiated, the distributor's own discount beside the
-- ordinary one, when the balance falls due, and his notes. None of it had a column, so the screen could show
-- the fields and the invoice would not remember them - a number on a screen is not a record.

ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS cash_paid NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS company_discount_amount NUMERIC(18,2) NOT NULL DEFAULT 0;
ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS real_purchase_price NUMERIC(18,2);
ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS notes TEXT;

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_supplier_invoices_cash_paid') THEN
        ALTER TABLE supplier_invoices ADD CONSTRAINT ck_supplier_invoices_cash_paid CHECK (cash_paid >= 0);
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_supplier_invoices_company_discount') THEN
        ALTER TABLE supplier_invoices
            ADD CONSTRAINT ck_supplier_invoices_company_discount CHECK (company_discount_amount >= 0);
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_supplier_invoices_real_purchase') THEN
        ALTER TABLE supplier_invoices
            ADD CONSTRAINT ck_supplier_invoices_real_purchase CHECK (real_purchase_price IS NULL OR real_purchase_price >= 0);
    END IF;
END $$;

-- Who typed the invoice and who last changed it. A posted invoice is a document somebody signed, and the
-- question "who changed this number" has to have an answer in the row itself.
ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS entered_by UUID REFERENCES users(id);
ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS last_edited_by UUID REFERENCES users(id);
ALTER TABLE supplier_invoices ADD COLUMN IF NOT EXISTS last_edited_at TIMESTAMPTZ;
