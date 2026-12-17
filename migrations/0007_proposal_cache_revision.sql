BEGIN;
SELECT pg_advisory_xact_lock(20602001);
DO $migration$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 6) THEN
        RAISE EXCEPTION 'Migration 0006 must be applied first';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 7) THEN
        CREATE TABLE cotaflow.proposal_cache_revision (
            singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
            namespace_id uuid NOT NULL DEFAULT gen_random_uuid(),
            revision bigint NOT NULL DEFAULT 0 CHECK (revision >= 0)
        );
        INSERT INTO cotaflow.proposal_cache_revision DEFAULT VALUES;

        CREATE FUNCTION cotaflow.bump_proposal_cache_revision() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $function$
        BEGIN
            UPDATE cotaflow.proposal_cache_revision SET revision = revision + 1 WHERE singleton;
            RETURN NULL;
        END;
        $function$;
        REVOKE ALL ON FUNCTION cotaflow.bump_proposal_cache_revision() FROM PUBLIC;
        CREATE TRIGGER proposal_cache_revision_change
            AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON cotaflow.proposals
            FOR EACH STATEMENT EXECUTE FUNCTION cotaflow.bump_proposal_cache_revision();
        INSERT INTO cotaflow.schema_migrations(version) VALUES (7);
    END IF;
END;
$migration$;
COMMIT;
