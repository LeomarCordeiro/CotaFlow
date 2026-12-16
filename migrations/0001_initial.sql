-- CotaFlow 0.2.0. Execute only against the dedicated lab database.
-- The migration is transactional, serialized, and tracked. No DROP/TRUNCATE.
BEGIN;
SELECT pg_advisory_xact_lock(20602001);
CREATE SCHEMA IF NOT EXISTS cotaflow;
CREATE TABLE IF NOT EXISTS cotaflow.schema_migrations (
    version integer PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT now()
);

DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 1) THEN
        CREATE TABLE cotaflow.proposals (
            id uuid PRIMARY KEY,
            group_code varchar(64) NOT NULL,
            applicant_code varchar(64) NOT NULL,
            status varchar(16) NOT NULL,
            rejection_reason varchar(240),
            created_at timestamptz NOT NULL,
            updated_at timestamptz NOT NULL,
            version bigint NOT NULL,
            CONSTRAINT proposals_nonempty_id CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
            CONSTRAINT proposals_group_code CHECK (group_code COLLATE "C" ~ '^[A-Z0-9_-]{1,64}$'),
            CONSTRAINT proposals_applicant_code CHECK (applicant_code COLLATE "C" ~ '^[A-Z0-9_-]{1,64}$'),
            CONSTRAINT proposals_status_version CHECK (
                (status = 'Draft' AND version = 1) OR
                (status = 'Submitted' AND version = 2) OR
                (status IN ('Approved', 'Rejected') AND version = 3)
            ),
            CONSTRAINT proposals_rejection_reason CHECK (
                (status = 'Rejected' AND rejection_reason IS NOT NULL
                    AND length(btrim(rejection_reason)) > 0
                    AND rejection_reason = btrim(rejection_reason)) OR
                (status <> 'Rejected' AND rejection_reason IS NULL)
            ),
            CONSTRAINT proposals_valid_dates CHECK (updated_at >= created_at)
        );
        CREATE INDEX ix_proposals_created_id
            ON cotaflow.proposals (created_at DESC, id);
        CREATE INDEX ix_proposals_status_created_id
            ON cotaflow.proposals (status, created_at DESC, id);
        INSERT INTO cotaflow.schema_migrations(version) VALUES (1);
    END IF;
END;
$migration$;
COMMIT;
