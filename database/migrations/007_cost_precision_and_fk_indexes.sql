-- 1. sale_item_batches.unit_cost was NUMERIC(18,2) while batches.effective_unit_cost is
--    NUMERIC(18,4): the snapshot rounded away the landed cost and the COGS of a sale was a few
--    piastres off per unit. Same scale in both.
ALTER TABLE sale_item_batches
    ALTER COLUMN unit_cost TYPE NUMERIC(18,4);

-- 2. Indexes on the foreign-key paths the hot reads walk. Idempotent, so a database that already has
--    them from the schema file is untouched.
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
