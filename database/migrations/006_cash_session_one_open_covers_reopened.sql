-- ux_cash_sessions_one_open only covered status = 'OPEN', so a register could carry a REOPENED session
-- and a new OPEN session at the same time: two shifts claiming one drawer. Recreate the index over both
-- open states. Idempotent: the schema already declares the widened index on a fresh database, and
-- re-running this drops and recreates exactly the same one.
-- A database that already carries the fault - one register with two open shifts - cannot take the widened
-- index, and the installer would stop there. The older of the two is closed first, which is what a pharmacist
-- would have to do by hand anyway: the drawer belongs to the shift that is actually running.
WITH duplicates AS (
    SELECT id, row_number() OVER (PARTITION BY register_id ORDER BY opened_at DESC, id) AS position
    FROM cash_sessions
    WHERE status IN ('OPEN', 'REOPENED')
)
UPDATE cash_sessions s
SET status = 'CLOSED', closed_at = COALESCE(s.closed_at, NOW())
FROM duplicates d
WHERE s.id = d.id AND d.position > 1;

DROP INDEX IF EXISTS ux_cash_sessions_one_open;

CREATE UNIQUE INDEX ux_cash_sessions_one_open
    ON cash_sessions (register_id)
    WHERE status IN ('OPEN', 'REOPENED');
