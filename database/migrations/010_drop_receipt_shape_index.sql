-- 009 put a unique index over what identifies a receipt - branch, customer, amount, reference, shift - for a
-- caller that could not send a request id. It refuses a payment the pharmacist genuinely just took: the same
-- customer handing over the same amount twice in one shift is ordinary, with a balance paid in two goes and
-- with partial payments, and when neither payment carries a reference the index cannot tell them apart. The
-- pharmacist then meets "already recorded" for money that was really taken.
--
-- The request id carries the job: the desktop mints one per payment dialog and sends it with every press, so a
-- retry after a lost response answers with the receipt already written. A guard that refuses real payments is
-- worse than the duplicate it was meant to stop.
DROP INDEX IF EXISTS ux_payments_receipt_shape;
