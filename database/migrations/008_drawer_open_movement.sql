-- A drawer opened without a sale is an event with no money in it: the cashier takes change out, or a
-- customer asks to break a note. It has to be recorded where the shift's own movements are read, so the
-- end-of-day sheet can show it, and it must not move the expected cash by a piastre.
--
-- The table allowed no zero amounts and had no such movement type. Both are widened for this one type only:
-- every other movement still has to carry money.
ALTER TABLE cash_movements DROP CONSTRAINT IF EXISTS cash_movements_movement_type_check;
ALTER TABLE cash_movements ADD CONSTRAINT cash_movements_movement_type_check CHECK (movement_type IN (
    'OPENING','CASH_SALE','CUSTOMER_RECEIPT','CASH_REFUND',
    'EXPENSE','SUPPLIER_PAYMENT','TRANSFER_IN','TRANSFER_OUT',
    'OWNER_DRAW','ADJUSTMENT','DRAWER_OPEN'
));

ALTER TABLE cash_movements DROP CONSTRAINT IF EXISTS cash_movements_amount_check;
ALTER TABLE cash_movements ADD CONSTRAINT cash_movements_amount_check
    CHECK (amount <> 0 OR movement_type = 'DRAWER_OPEN');
