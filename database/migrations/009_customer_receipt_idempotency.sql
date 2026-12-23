-- A customer receipt that is retried must not take the money twice. A lost response is normal on a counter
-- network: the cashier presses again, and before this the second press minted a new payment id, took the next
-- number from the branch's CUSTOMER_RECEIPT sequence, and wrote a second payments row, ledger line and drawer
-- movement. The money came off the account twice and the drawer was short by it at closing.
--
-- The client sends a request id with the receipt. It is stored on the payment and unique per branch, so a
-- retry carrying the same id finds the receipt already written and answers with it instead of writing another.
ALTER TABLE payments ADD COLUMN IF NOT EXISTS request_id UUID;

CREATE UNIQUE INDEX IF NOT EXISTS ux_payments_branch_request
    ON payments (branch_id, request_id)
    WHERE request_id IS NOT NULL;

-- A caller that cannot send a request id is protected by what identifies a receipt: the same customer, amount,
-- reference and shift cannot be written twice. Two genuine receipts of the same amount in one shift differ by
-- their reference, which the cashier types for a transfer and which the receipt prints.
CREATE UNIQUE INDEX IF NOT EXISTS ux_payments_receipt_shape
    ON payments (branch_id, customer_id, amount, COALESCE(reference_number, ''),
                 COALESCE(cash_session_id, '00000000-0000-0000-0000-000000000000'::uuid))
    WHERE request_id IS NULL AND payment_direction = 'CUSTOMER_IN';
