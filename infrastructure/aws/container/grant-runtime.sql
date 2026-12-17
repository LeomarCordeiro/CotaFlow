\getenv runtime_password COTAFLOW_DB_PASSWORD

BEGIN;
SELECT pg_advisory_xact_lock(20602001);

SELECT 'CREATE ROLE cotaflow_app LOGIN'
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cotaflow_app')
\gexec

ALTER ROLE cotaflow_app NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD :'runtime_password';
GRANT CONNECT ON DATABASE cotaflow TO cotaflow_app;
GRANT USAGE ON SCHEMA cotaflow TO cotaflow_app;
GRANT SELECT ON cotaflow.schema_migrations TO cotaflow_app;
GRANT SELECT, INSERT, UPDATE ON cotaflow.proposals TO cotaflow_app;
GRANT SELECT, INSERT ON cotaflow.proposal_audit, cotaflow.idempotency_records TO cotaflow_app;
GRANT SELECT, INSERT ON cotaflow.proposal_outbox TO cotaflow_app;
GRANT UPDATE (published_at, attempts, available_at, dead_at, last_error) ON cotaflow.proposal_outbox TO cotaflow_app;
GRANT SELECT, INSERT ON cotaflow.proposal_event_queue TO cotaflow_app;
GRANT UPDATE (consumed_at, attempts, available_at, dead_at, last_error) ON cotaflow.proposal_event_queue TO cotaflow_app;
GRANT SELECT (event_id), INSERT ON cotaflow.proposal_event_inbox TO cotaflow_app;
GRANT SELECT, INSERT ON cotaflow.proposal_event_projection TO cotaflow_app;
GRANT UPDATE (proposal_version, event_id, event_type, occurred_at) ON cotaflow.proposal_event_projection TO cotaflow_app;
GRANT SELECT, INSERT ON cotaflow.proposal_attachments, cotaflow.proposal_attachment_audit TO cotaflow_app;
GRANT UPDATE (completed_at) ON cotaflow.proposal_attachments TO cotaflow_app;
GRANT USAGE ON SEQUENCE cotaflow.proposal_attachment_audit_id_seq TO cotaflow_app;
GRANT SELECT ON cotaflow.proposal_cache_revision TO cotaflow_app;
COMMIT;

\unset runtime_password
