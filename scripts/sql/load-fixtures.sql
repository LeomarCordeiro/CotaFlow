-- Only run in the disposable Compose database used by test-load.ps1.
INSERT INTO cotaflow.proposals
    (id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version)
SELECT ('10000000-0000-4000-8000-' || lpad(to_hex(i), 12, '0'))::uuid,
       'GRP-DEMO', 'LOAD-' || i, status,
       CASE WHEN status = 'Rejected' THEN 'Motivo de teste' END,
       timestamp with time zone '2025-01-01 00:00:00+00' + i * interval '1 second',
       timestamp with time zone '2025-01-01 00:00:00+00' + i * interval '1 second',
       CASE status WHEN 'Draft' THEN 1 WHEN 'Submitted' THEN 2 ELSE 3 END
FROM generate_series(1, :fixture_rows) AS rows(i)
CROSS JOIN LATERAL (VALUES ((ARRAY['Draft','Submitted','Approved','Rejected'])[1 + ((i - 1) % 4)])) AS fixture(status);

ANALYZE cotaflow.proposals;
