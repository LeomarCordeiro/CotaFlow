# Estudo 04 — HTTP externo e idempotência

## Ordem de leitura

1. Integration.cs: porta de saída IGroupCatalog.
2. HttpGroupCatalog.cs: adapter, HttpClient, CancellationToken e classificação de erros.
3. Idempotency.cs: fingerprint e snapshot.
4. ProposalService.cs: regra de negócio, replay prévio e integração.
5. PostgresProposalRepository.cs: locks, revalidação, CAS e transação.
6. migrations/0003_idempotency.sql.
7. HttpGroupCatalogTests, ProposalServiceTests e PostgresRepositoryTests.

## Analogias

| C# | Python | Rust |
|---|---|---|
| HttpClient | httpx.AsyncClient | reqwest::Client |
| CancellationTokenSource | asyncio timeout/cancel | tokio timeout/token |
| SHA256.HashData | hashlib.sha256 | sha2 |
| using/await using | with/async with | RAII |
| pg_advisory_xact_lock | psycopg SQL | sqlx SQL |

## Laboratórios

- Inicie o mock separado. Compare GRP-DEMO, GRP-CLOSED, GRP-FLAKY e GRP-SLOW.
- Execute smoke-integration.ps1. Reinicie o mock para observar o comportamento inicial de GRP-FLAKY.
- Faça POST com UUID; repita após aprovar. Compare a resposta original com GET atual.
- Altere os dados mantendo o UUID: 409.
- Execute os testes reais PostgreSQL: duas chamadas concorrentes com a mesma chave retornam o mesmo ID, chaves diferentes disputam a versão, falha de auditoria reverte também o registro idempotente.
- Reinicie a API e pare o mock entre create e verify do smoke persistente: replay deve funcionar sem a dependência externa.
- Explique por que não devemos fazer retry cego de POST externo nem manter a transação DB aberta durante uma chamada HTTP de rede.

## Evidências

Build, testes, migrations reaplicadas, logs sanitizados dos dois processos, códigos 422/504, resultado do replay e auditoria sem duplicação. Não compartilhe segredo ou JWT. Se modificar o código no Codex, registre os ajustes antes do próximo ZIP.
