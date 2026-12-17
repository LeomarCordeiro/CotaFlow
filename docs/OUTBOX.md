# Eventos de propostas e outbox PostgreSQL

Na API v1.1.0, `Proposal` cria um evento imutável a cada mudança válida. Reconstituir uma proposta do banco ou da resposta armazenada para replay não cria um evento. A aplicação continua a gravar pela porta de repositório. O adaptador PostgreSQL grava a proposta, a auditoria, a resposta de idempotência e o evento na mesma transação.

| Tipo de evento | Versão da proposta |
| --- | ---: |
| `proposal.created` | 1 |
| `proposal.submitted` | 2 |
| `proposal.approved` | 3 |
| `proposal.rejected` | 3 |

Cada registro tem um UUID `event_id`, o ID e a versão da proposta, o tipo do evento, a versão do esquema do evento e a data da mudança. A tabela omite o usuário, os códigos do candidato e do grupo, o motivo de rejeição e a chave de idempotência. As informações de auditoria seguem na tabela de auditoria.

## Garantias

- A transação inteira é revertida se a gravação da auditoria, da resposta idempotente ou do evento falhar. Uma nova tentativa da mesma operação pode prosseguir após a causa da falha ser resolvida.
- Um replay bem-sucedido retorna a resposta armazenada sem inserir outro evento. A atualização por versão e a restrição única em `(proposal_id, proposal_version)` impedem dois eventos confirmados para a mesma versão.
- A migração 0004 preserva as propostas anteriores sem criar eventos históricos. Mudanças futuras nessas propostas geram os eventos correspondentes.
- O adaptador PostgreSQL oferece a garantia de persistência. O adaptador em memória serve para demonstrações e testes sem persistência.

## Operação local

Aplique a migração com `scripts/migrate.ps1` ou com o serviço de migração do Compose. Para conferir as pendências, use uma conexão com permissão de leitura no banco dedicado.

```sql
SELECT event_type, count(*) AS pending, min(occurred_at) AS oldest
FROM cotaflow.proposal_outbox
WHERE published_at IS NULL
GROUP BY event_type
ORDER BY event_type;
```

Na v1.1.0, `published_at` permanece nulo e as pendências acumulam. A v1.2.0 está planejada para publicar os registros com retries e backoff, tratar falhas e instrumentar a entrega. A gravação única por versão no PostgreSQL não implica entrega única por um broker. Se o worker publicar e cair antes de registrar a confirmação, uma tentativa posterior poderá reenviar o mesmo `event_id`. A deduplicação no consumidor deverá usar esse ID.

## Verificação local

O build Release da solução terminou sem avisos. Passaram 26 testes de domínio, aplicação e componentes, 5 testes HTTP e 12 testes do frontend. Os 5 testes em PostgreSQL 18 confirmaram os quatro tipos de evento, concorrência, replay e rollback por falhas na auditoria e na própria outbox.

O script PowerShell aplicou as migrações duas vezes em um banco descartável. Uma atualização separada do schema da v1.0.0 confirmou a preservação de uma proposta antiga e zero eventos retroativos. A conta de runtime do PostgreSQL recebeu apenas `INSERT` na outbox no teste local das permissões.

Os quatro cenários Playwright passaram no Edge contra a pilha reconstruída pelo Docker Compose. O smoke confirmou as decisões e os três registros de auditoria de cada proposta após recriar os contêineres com o mesmo volume. A validação local do workflow foi feita com `actionlint`.

```powershell
dotnet test CotaFlow.slnx -c Release
# Configure COTAFLOW_TEST_DATABASE_URL para um cotaflow_test com migrações 0001 a 0004.
dotnet test tests/CotaFlow.PostgresTests -c Release
npm.cmd --prefix frontend test
pwsh -NoProfile -File scripts/test-fullstack.ps1 -BrowserChannel msedge
```
