-- Apply after 0002. Historical v0.3 commands are not backfilled with invented keys.
BEGIN;
SELECT pg_advisory_xact_lock(20602001);
DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 2) THEN
        RAISE EXCEPTION 'Migration 0002 must be applied first';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 3) THEN
        CREATE TABLE cotaflow.idempotency_records (
            actor_subject varchar(64) NOT NULL CHECK (length(btrim(actor_subject)) > 0),
            idempotency_key uuid NOT NULL CHECK (idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid),
            fingerprint varchar(64) NOT NULL CHECK (fingerprint COLLATE "C" ~ '^[A-F0-9]{64}$'),
            proposal_id uuid NOT NULL REFERENCES cotaflow.proposals(id) ON DELETE RESTRICT,
            result_json jsonb NOT NULL CHECK (jsonb_typeof(result_json) = 'object'),
            recorded_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (actor_subject, idempotency_key)
        );
        CREATE INDEX ix_idempotency_proposal ON cotaflow.idempotency_records (proposal_id);
        INSERT INTO cotaflow.schema_migrations(version) VALUES (3);
    END IF;
END;
$migration$;
COMMIT;
