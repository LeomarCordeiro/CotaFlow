BEGIN;
SELECT pg_advisory_xact_lock(20602001);
DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 4) THEN
        RAISE EXCEPTION 'Migration 0004 must be applied first';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 5) THEN
        ALTER TABLE cotaflow.proposal_outbox
            ADD COLUMN trace_parent varchar(55),
            ADD COLUMN attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
            ADD COLUMN available_at timestamptz NOT NULL DEFAULT statement_timestamp(),
            ADD COLUMN dead_at timestamptz,
            ADD COLUMN last_error varchar(5),
            ADD CHECK (published_at IS NULL OR dead_at IS NULL);
        DROP INDEX cotaflow.ix_proposal_outbox_pending;
        CREATE INDEX ix_proposal_outbox_pending
            ON cotaflow.proposal_outbox (available_at, occurred_at, event_id)
            WHERE published_at IS NULL AND dead_at IS NULL;

        CREATE TABLE cotaflow.proposal_event_queue (
            event_id uuid PRIMARY KEY,
            proposal_id uuid NOT NULL,
            proposal_version bigint NOT NULL,
            event_type text NOT NULL,
            schema_version smallint NOT NULL,
            occurred_at timestamptz NOT NULL,
            trace_parent varchar(55),
            attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
            available_at timestamptz NOT NULL DEFAULT statement_timestamp(),
            consumed_at timestamptz,
            dead_at timestamptz,
            last_error varchar(5),
            CHECK (consumed_at IS NULL OR dead_at IS NULL)
        );
        CREATE INDEX ix_proposal_event_queue_pending
            ON cotaflow.proposal_event_queue (available_at, occurred_at, event_id)
            WHERE consumed_at IS NULL AND dead_at IS NULL;

        CREATE TABLE cotaflow.proposal_event_inbox (
            event_id uuid PRIMARY KEY,
            consumed_at timestamptz NOT NULL DEFAULT statement_timestamp()
        );
        CREATE TABLE cotaflow.proposal_event_projection (
            proposal_id uuid PRIMARY KEY,
            proposal_version bigint NOT NULL,
            event_id uuid NOT NULL,
            event_type text NOT NULL,
            occurred_at timestamptz NOT NULL
        );
        INSERT INTO cotaflow.schema_migrations(version) VALUES (5);
    END IF;
END;
$migration$;
COMMIT;
