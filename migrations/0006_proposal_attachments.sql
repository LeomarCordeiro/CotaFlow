BEGIN;
SELECT pg_advisory_xact_lock(20602001);
DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 5) THEN
        RAISE EXCEPTION 'Migration 0005 must be applied first';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 6) THEN
        CREATE TABLE cotaflow.proposal_attachments (
            id uuid PRIMARY KEY,
            proposal_id uuid NOT NULL REFERENCES cotaflow.proposals(id) ON DELETE RESTRICT,
            actor_subject varchar(64) NOT NULL,
            idempotency_key uuid NOT NULL,
            file_name varchar(128) NOT NULL,
            size_bytes integer NOT NULL CHECK (size_bytes BETWEEN 5 AND 5242880),
            sha256 bytea NOT NULL CHECK (octet_length(sha256) = 32),
            reserved_at timestamptz NOT NULL DEFAULT statement_timestamp(),
            completed_at timestamptz,
            UNIQUE (proposal_id, actor_subject, idempotency_key)
        );
        CREATE INDEX ix_proposal_attachments_ready ON cotaflow.proposal_attachments (proposal_id, completed_at, id)
            WHERE completed_at IS NOT NULL;
        CREATE TABLE cotaflow.proposal_attachment_audit (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            attachment_id uuid NOT NULL REFERENCES cotaflow.proposal_attachments(id) ON DELETE RESTRICT,
            actor_subject varchar(64) NOT NULL,
            actor_role varchar(16) NOT NULL,
            action varchar(16) NOT NULL,
            occurred_at timestamptz NOT NULL DEFAULT statement_timestamp(),
            CHECK ((action = 'Uploaded' AND actor_role = 'Operator') OR
                   (action = 'Downloaded' AND actor_role IN ('Operator', 'Reviewer')))
        );
        CREATE INDEX ix_proposal_attachment_audit_attachment ON cotaflow.proposal_attachment_audit (attachment_id, id);
        CREATE UNIQUE INDEX ux_proposal_attachment_audit_upload ON cotaflow.proposal_attachment_audit (attachment_id)
            WHERE action = 'Uploaded';
        INSERT INTO cotaflow.schema_migrations(version) VALUES (6);
    END IF;
END;
$migration$;
COMMIT;
