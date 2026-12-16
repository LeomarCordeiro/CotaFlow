# Laboratório SQL — PostgreSQL

Execute apenas no banco dedicado do projeto. A API armazena códigos sintéticos, não dados pessoais.

## Inspecionar migração e modelagem

```sql
SELECT version, applied_at FROM cotaflow.schema_migrations ORDER BY version;

SELECT column_name, data_type, is_nullable
FROM information_schema.columns
WHERE table_schema = 'cotaflow' AND table_name = 'proposals'
ORDER BY ordinal_position;

SELECT conname, pg_get_constraintdef(oid)
FROM pg_constraint
WHERE conrelid = 'cotaflow.proposals'::regclass
ORDER BY conname;

SELECT indexname, indexdef
FROM pg_indexes
WHERE schemaname = 'cotaflow' AND tablename = 'proposals';
```

## Consultas de leitura

```sql
SELECT id, applicant_code, status, version, created_at
FROM cotaflow.proposals
ORDER BY created_at DESC, id ASC
LIMIT 20;

SELECT status, count(*) AS total
FROM cotaflow.proposals
GROUP BY status
ORDER BY status;

EXPLAIN (ANALYZE, BUFFERS)
SELECT id, applicant_code, status, version
FROM cotaflow.proposals
WHERE status = 'Approved'
ORDER BY created_at DESC, id ASC
LIMIT 20;
```

O otimizador pode preferir uma varredura sequencial em tabelas pequenas. A existência do índice não garante seu uso nem demonstra ganho de desempenho. Registre o plano e compare em um conjunto de teste maior antes de fazer afirmações sobre performance.

## Concorrência otimista

A persistência realiza uma atualização condicional por identificador, estado e versão esperados. Se duas operações competirem a partir da mesma versão, apenas uma pode alterar aquela versão. A segunda recebe zero linhas afetadas; o caso de uso traduz isso em conflito HTTP 409.

Não execute UPDATE manual em dados que deseja preservar. As verificações da migration não substituem todas as transições do domínio; SQL direto deve ser reservado a administração e testes controlados.

## Auditoria v0.3

```sql
SELECT version, applied_at FROM cotaflow.schema_migrations ORDER BY version;
SELECT proposal_id, proposal_version, actor_subject, actor_role,
       action, from_status, to_status, occurred_at
FROM cotaflow.proposal_audit
ORDER BY proposal_id, proposal_version;
```

Propostas anteriores à v0.3 podem não ter histórico completo: não foram inventados eventos retroativos. Não altere a trilha manualmente.

## Idempotência v0.4

```sql
SELECT actor_subject, idempotency_key, proposal_id, recorded_at,
       result_json ->> 'Status' AS status_snapshot,
       result_json ->> 'Version' AS versao_snapshot
FROM cotaflow.idempotency_records
ORDER BY recorded_at DESC;
```

O status serializado pelo JsonSerializer padrão é o valor numérico do enum; compare a versão do snapshot com a versão atual. A PK é actor_subject + idempotency_key. Não apague registros para repetir comandos; a retenção será tratada separadamente.
