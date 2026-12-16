-- Executed by psql. All synthetic rows and indexes live in an ON COMMIT DROP temp table.
\if :{?rows}
\else
\set rows 20000
\endif
\set ON_ERROR_STOP on
BEGIN;
DO $guard$
BEGIN
    IF current_database() !~ '^cotaflow_(dev|test|perf)(_[a-z0-9_]+)?$' THEN
        RAISE EXCEPTION 'Use a dedicated CotaFlow lab database';
    END IF;
END;
$guard$;
\qecho ==== BENCHMARK / synthetic rows / session-local table ====
SELECT current_database() AS lab_database, version() AS postgres_version, :'rows'::int AS synthetic_rows;
CREATE TEMP TABLE bench_proposals (LIKE cotaflow.proposals INCLUDING ALL) ON COMMIT DROP;
INSERT INTO bench_proposals(id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version)
SELECT md5('cotaflow-bench-' || n::text)::uuid, 'GRP-PERF', 'CAND-' || n::text, state,
       CASE WHEN state = 'Rejected' THEN 'Synthetic rejection' ELSE NULL END,
       now() - make_interval(secs => n::double precision),
       now() - make_interval(secs => n::double precision),
       CASE state WHEN 'Draft' THEN 1 WHEN 'Submitted' THEN 2 ELSE 3 END
FROM (
    SELECT n, CASE n % 4 WHEN 0 THEN 'Draft' WHEN 1 THEN 'Submitted'
                       WHEN 2 THEN 'Approved' ELSE 'Rejected' END AS state
    FROM generate_series(1, :'rows'::int) AS n
) AS synthetic;
ANALYZE bench_proposals;
SELECT count(*) AS actual_rows FROM bench_proposals;
\qecho ==== INDEXES COPIED FROM MIGRATION 0001 ====
SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = (SELECT nspname FROM pg_namespace WHERE oid = pg_my_temp_schema()) AND tablename = 'bench_proposals';
\qecho ==== A / optimizer chooses plan / first page ====
EXPLAIN (ANALYZE, BUFFERS, SETTINGS)
SELECT id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version
FROM bench_proposals WHERE status = 'Approved' ORDER BY created_at DESC, id ASC LIMIT 20 OFFSET 0;
\qecho ==== B / optimizer chooses plan / deep page ====
EXPLAIN (ANALYZE, BUFFERS, SETTINGS)
SELECT id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version
FROM bench_proposals WHERE status = 'Approved' ORDER BY created_at DESC, id ASC
LIMIT 20 OFFSET LEAST(1000, :'rows'::int / 8);
\qecho ==== C / filtered count (separate query in repository) ====
EXPLAIN (ANALYZE, BUFFERS, SETTINGS)
SELECT count(*) FROM bench_proposals WHERE status = 'Approved';
\qecho ==== D / discourage index plans in this transaction / first page ====
SET LOCAL enable_indexscan = off;
SET LOCAL enable_indexonlyscan = off;
SET LOCAL enable_bitmapscan = off;
EXPLAIN (ANALYZE, BUFFERS, SETTINGS)
SELECT id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version
FROM bench_proposals WHERE status = 'Approved' ORDER BY created_at DESC, id ASC LIMIT 20 OFFSET 0;
\qecho ==== E / same forced planner settings / deep page ====
EXPLAIN (ANALYZE, BUFFERS, SETTINGS)
SELECT id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version
FROM bench_proposals WHERE status = 'Approved' ORDER BY created_at DESC, id ASC
LIMIT 20 OFFSET LEAST(1000, :'rows'::int / 8);
ROLLBACK;
\qecho ==== FINISHED / no persistent data or index modified ====
