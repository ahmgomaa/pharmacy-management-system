-- Sale invoices and sales-return numbers are allocated from number_sequences per branch and per
-- period. The schema used to declare both columns globally UNIQUE, so the second branch to issue
-- INV-2026-000001 (or RET-2026-000001) failed with a duplicate-key error. Scope uniqueness to the
-- branch that issued the document, which is the unit the sequence belongs to.

DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'sales_invoice_number_key'
          AND conrelid = 'sales'::regclass
    ) THEN
        ALTER TABLE sales DROP CONSTRAINT sales_invoice_number_key;
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_branch_invoice
    ON sales (branch_id, invoice_number);

DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'sales_returns_return_number_key'
          AND conrelid = 'sales_returns'::regclass
    ) THEN
        ALTER TABLE sales_returns DROP CONSTRAINT sales_returns_return_number_key;
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_returns_branch_number
    ON sales_returns (branch_id, return_number);
