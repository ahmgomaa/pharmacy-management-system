-- Idempotent append-only role hardening script for PostgreSQL 16+.
-- Creates or updates the runtime pms_app role so append-only ledgers and audit
-- tables cannot be modified or deleted by the application layer.
--
-- Usage:
--   psql -v ON_ERROR_STOP=1 -v pms_app_password="'<managed-secret>'" -f database/security/apply_pms_app_grants.sql

\if :{?pms_app_password}
\else
  \set pms_app_password '''pms_app_local_only'''
\endif

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pms_app') THEN
        CREATE ROLE pms_app LOGIN;
    END IF;
END
$$;

ALTER ROLE pms_app WITH PASSWORD :pms_app_password;

GRANT USAGE ON SCHEMA public TO pms_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO pms_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO pms_app;

ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO pms_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO pms_app;

-- Enforce append-only semantics on immutable regulatory, inventory, and financial ledgers.
REVOKE UPDATE, DELETE, TRUNCATE ON TABLE
    audit_logs,
    dispensing_checks,
    stock_movements,
    controlled_register_entries,
    customer_ledger,
    supplier_ledger,
    cash_movements,
    journal_entries,
    journal_lines,
    login_events
FROM pms_app;
