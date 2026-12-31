-- A handover that is retried must not be signed twice. The handover id is a fresh Guid, so a second press of the
-- button - or a retry after a dropped connection - wrote a second signature on the same drawer and the shift then
-- read two handovers where one happened. The client sends a request id with the handover; it is stored and unique
-- per branch, so a retry carrying the same id answers with the row already written.
ALTER TABLE drawer_handovers ADD COLUMN IF NOT EXISTS request_id UUID;

CREATE UNIQUE INDEX IF NOT EXISTS ux_drawer_handovers_branch_request
    ON drawer_handovers (request_id)
    WHERE request_id IS NOT NULL;
