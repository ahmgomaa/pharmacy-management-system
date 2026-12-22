-- ux_cash_sessions_one_open only covered status = 'OPEN', so a register could carry a REOPENED session
-- and a new OPEN session at the same time: two shifts claiming one drawer. Recreate the index over both
-- open states. Idempotent: the schema already declares the widened index on a fresh database, and
-- re-running this drops and recreates exactly the same one.
DROP INDEX IF EXISTS ux_cash_sessions_one_open;

CREATE UNIQUE INDEX ux_cash_sessions_one_open
    ON cash_sessions (register_id)
    WHERE status IN ('OPEN', 'REOPENED');
