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

## Publicação e consumo na v1.2.0

O worker roda dentro do processo da API. Dois loops independentes operam pelas portas de publicação e consumo da aplicação, com um adaptador PostgreSQL para a fila local.

```text
API → proposta + auditoria + resposta idempotente + outbox
Worker/publicação → fila local + confirmação na outbox
Worker/consumo → inbox + projeção + confirmação na fila
```

Cada etapa usa uma transação curta com `FOR UPDATE SKIP LOCKED`. Instâncias concorrentes podem processar linhas diferentes. Na publicação, a confirmação e a inserção na fila são atômicas. No consumo, a confirmação, o recibo da inbox e a atualização da projeção também são atômicos. Uma queda antes do commit libera o bloqueio e deixa o evento elegível para outra tentativa.

A fila e a inbox usam `event_id` como chave única. O processamento admite novas tentativas e duplicidades, com efeito idempotente no PostgreSQL. O worker pode processar fora de ordem. A projeção aplica somente versões maiores que a versão armazenada, inclusive quando uma versão anterior ainda aguarda retentativa. A projeção é assíncrona e não participa das decisões da API. A v1.3.0 acrescenta o transporte opcional [SNS/SQS](MESSAGING.md).

## Operação local

Aplique a migração 0005 com `scripts/migrate.ps1` ou com o serviço de migração do Compose antes de iniciar a API. Os eventos pendentes da v1.1.0 ficam elegíveis para entrega e preservam seus IDs. O worker inicia automaticamente quando o armazenamento é PostgreSQL. Para pausar as duas etapas, use `COTAFLOW_OUTBOX_ENABLED=false` no Compose ou `Outbox__Enabled=false` ao executar a API diretamente.

| Variável da API | Padrão |
| --- | ---: |
| `Outbox__PollMilliseconds` | 500 |
| `Outbox__MaxAttempts` | 5 |
| `Outbox__InitialDelaySeconds` | 1 |
| `Outbox__MaxDelaySeconds` | 30 |

Uma falha SQL durante a entrega reverte os efeitos daquela tentativa. A mesma transação registra o SQLSTATE, o número de tentativas e quando o evento ficará disponível. O atraso dobra a cada falha até o teto. Ao esgotar as tentativas, a linha recebe `dead_at` e sai da seleção automática. Falhas de conexão impedem a gravação de estado e aplicam backoff ao loop até o banco voltar. Cada etapa tem seu próprio orçamento de tentativas.

Para localizar pendências e falhas terminais, consulte o banco dedicado com uma conta de leitura.

```sql
SELECT 'publish' AS stage, event_id, attempts, available_at, dead_at, last_error
FROM cotaflow.proposal_outbox WHERE published_at IS NULL
UNION ALL
SELECT 'consume', event_id, attempts, available_at, dead_at, last_error
FROM cotaflow.proposal_event_queue WHERE consumed_at IS NULL;
```

Depois de corrigir a causa, reative pelo `event_id` na tabela da etapa que falhou. Use `proposal_event_queue` no lugar de `proposal_outbox` quando a falha for no consumo. Preserve os recibos da inbox para manter a deduplicação.

```sql
UPDATE cotaflow.proposal_outbox
SET attempts = 0, available_at = statement_timestamp(), dead_at = NULL, last_error = NULL
WHERE event_id = '<uuid-do-evento>'::uuid AND dead_at IS NOT NULL;
```

O worker registra `cotaflow.outbox.deliveries` e `cotaflow.outbox.delivery.duration` com os rótulos `stage` e `outcome`. O contexto W3C persistido encadeia os spans `outbox.publish` e `outbox.consume` ao trace de origem quando disponível. Logs de retentativa e falha terminal incluem etapa, ID do evento, tentativa e SQLSTATE. Os registros permanecem no PostgreSQL até uma política de retenção ser definida.

## Verificação local

Use um banco de teste descartável sem worker externo em execução. Os testes de entrega provocam falhas de gravação em cada etapa e verificam rollback, backoff, falha terminal e reprocessamento. O smoke full stack confere seis eventos e duas projeções depois de recriar os contêineres. Para incluir as métricas e os spans reais, suba a pilha de monitoramento e acrescente `-VerifyMonitoring`. [Como iniciar a pilha de monitoramento](MONITORING.md#subir-o-stack-de-monitoramento)

Na validação da v1.2.0 no Windows, passaram 31 testes .NET, incluindo 5 HTTP, 8 testes com PostgreSQL 18, 12 testes do frontend e 4 cenários Playwright no Edge. A reaplicação da migração preservou um evento pendente da v1.1.0 com o mesmo UUID. O Tempo recebeu os spans encadeados de publicação e consumo, e o Prometheus recebeu os contadores das duas etapas.

```powershell
dotnet test CotaFlow.slnx -c Release
# Configure COTAFLOW_TEST_DATABASE_URL para um cotaflow_test com migrações 0001 a 0005.
dotnet test tests/CotaFlow.PostgresTests -c Release
npm.cmd --prefix frontend test
pwsh -NoProfile -File scripts/test-fullstack.ps1 -BrowserChannel msedge -VerifyOutbox
```
