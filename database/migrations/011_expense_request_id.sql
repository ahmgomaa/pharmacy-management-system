-- An expense that is retried must not be booked twice. The expense id is a fresh Guid and the number is
-- derived from it, so a lost response and a second press wrote a second expense, drawer movement and journal
-- entry. The client sends a request id with the expense; it is stored and unique per branch, so a retry
-- carrying the same id answers with the entry already written.
ALTER TABLE expenses ADD COLUMN IF NOT EXISTS request_id UUID;

CREATE UNIQUE INDEX IF NOT EXISTS ux_expenses_branch_request
    ON expenses (branch_id, request_id)
    WHERE request_id IS NOT NULL;
