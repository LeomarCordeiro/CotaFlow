-- Apply after 0001, only in a dedicated CotaFlow database.
BEGIN;
SELECT pg_advisory_xact_lock(20602001);
DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 1) THEN
        RAISE EXCEPTION 'Migration 0001 must be applied first';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 2) THEN
        CREATE TABLE cotaflow.proposal_audit (
            id uuid PRIMARY KEY,
            proposal_id uuid NOT NULL REFERENCES cotaflow.proposals(id) ON DELETE RESTRICT,
            actor_subject varchar(64) NOT NULL CHECK (length(btrim(actor_subject)) > 0),
            actor_role varchar(16) NOT NULL,
            action varchar(16) NOT NULL,
            from_status varchar(16),
            to_status varchar(16) NOT NULL,
            proposal_version bigint NOT NULL,
            occurred_at timestamptz NOT NULL,
            CONSTRAINT proposal_audit_version_unique UNIQUE (proposal_id, proposal_version),
            CONSTRAINT proposal_audit_transition CHECK (
                (from_status IS NULL AND to_status = 'Draft' AND proposal_version = 1 AND action = 'Created' AND actor_role = 'Operator') OR
                (from_status IS NOT NULL AND from_status = 'Draft' AND to_status = 'Submitted' AND proposal_version = 2 AND action = 'Submitted' AND actor_role = 'Operator') OR
                (from_status IS NOT NULL AND from_status = 'Submitted' AND to_status = 'Approved' AND proposal_version = 3 AND action = 'Approved' AND actor_role = 'Reviewer') OR
                (from_status IS NOT NULL AND from_status = 'Submitted' AND to_status = 'Rejected' AND proposal_version = 3 AND action = 'Rejected' AND actor_role = 'Reviewer')
            )
        );
        INSERT INTO cotaflow.schema_migrations(version) VALUES (2);
    END IF;
END;
$migration$;
COMMIT;
