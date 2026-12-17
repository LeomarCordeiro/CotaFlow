-- Record only new proposal changes. Historical proposals and audits remain intact.
BEGIN;
SELECT pg_advisory_xact_lock(20602001);
DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 3) THEN
        RAISE EXCEPTION 'Migration 0003 must be applied first';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 4) THEN
        CREATE TABLE cotaflow.proposal_outbox (
            event_id uuid PRIMARY KEY CHECK (event_id <> '00000000-0000-0000-0000-000000000000'),
            proposal_id uuid NOT NULL REFERENCES cotaflow.proposals(id) ON DELETE RESTRICT,
            proposal_version bigint NOT NULL,
            event_type text NOT NULL,
            schema_version smallint NOT NULL DEFAULT 1 CHECK (schema_version > 0),
            occurred_at timestamptz NOT NULL,
            published_at timestamptz,
            CONSTRAINT proposal_outbox_version_unique UNIQUE (proposal_id, proposal_version),
            CONSTRAINT proposal_outbox_event_version CHECK (
                (proposal_version = 1 AND event_type = 'proposal.created') OR
                (proposal_version = 2 AND event_type = 'proposal.submitted') OR
                (proposal_version = 3 AND event_type IN ('proposal.approved', 'proposal.rejected'))
            )
        );
        CREATE INDEX ix_proposal_outbox_pending
            ON cotaflow.proposal_outbox (occurred_at, event_id) WHERE published_at IS NULL;
        INSERT INTO cotaflow.schema_migrations(version) VALUES (4);
    END IF;
END;
$migration$;
COMMIT;
