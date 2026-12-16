# Observabilidade — CotaFlow v0.5

## Três sinais

- **Logs:** JSON estruturado no stdout (timestamp UTC, nível, categoria, propriedades), correlação TraceId/SpanId em logs das requisições. Não há exportação OTLP de logs nesta versão; a coleta de stdout pode ser configurada em etapa posterior.
- **Métricas:** System.Diagnostics.Metrics, Meter "CotaFlow", coletadas pelo OpenTelemetry SDK; opcionalmente Console ou OTLP. Runtime e Npgsql também estão registrados.
- **Traces:** ActivitySource "CotaFlow", instrumentation ASP.NET Core e HttpClient, propagação W3C entre o CotaFlow API e o mock de catálogo. Operações repository.*, catalog.lookup e catalog.http_attempt aparecem como spans internos. A telemetria do mock usa um resource service.name distinto.

## Separação arquitetural

CotaFlow.Observability é BCL-only. CotaFlow.Observability.Hosting é o adaptador de configuração/exportação OpenTelemetry e middleware compartilhado. API compõe ObservedProposalRepository e ObservedGroupCatalog via DI; não modifica o contrato nem a atomicidade de escrita. Infrastructure emite métrica/span de cada tentativa HTTP. Os projetos Domain e Application não referenciam esses projetos, Npgsql, ASP.NET ou SDK OTel.

## Instrumentos

| Nome | Tipo | Unidade | Dimensões fixas |
|---|---|---|---|
| cotaflow.http.requests | Counter | request | método, template da rota, status, outcome |
| cotaflow.http.duration | Histogram | ms | idem |
| cotaflow.repository.operations | Counter | operation | provider, operation, outcome |
| cotaflow.repository.duration | Histogram | ms | idem |
| cotaflow.catalog.calls | Counter | call | dependency, outcome |
| cotaflow.catalog.duration | Histogram | ms | idem |
| cotaflow.catalog.attempts | Counter | attempt | dependency, outcome |
| cotaflow.catalog.attempt.duration | Histogram | ms | idem |
| cotaflow.catalog.retries | Counter | retry | reason |
| cotaflow.idempotency.results | Counter | command | operation, outcome |
| cotaflow.api.failures | Counter | failure | status, error.category |

Retries conta novas tentativas programadas, inclusive se o cancelamento ocorrer durante o backoff; attempts conta tentativas que efetivamente iniciaram. Idempotency results conta commits/replays das respostas e conflitos (operation=unknown para conflito reportado pelo handler). Repository duration abrange a operação completa, incluindo aquisição de conexão, lock, SQL e, quando aplicável, commit; não a latência exclusiva de uma sentença SQL. As métricas Npgsql distinguem duração de operações e dimensões do pool, com datasource fixo "cotaflow-postgres" para não expor string de conexão. CotaFlow usa ms; verifique a unidade declarada nas métricas do driver (algumas usam s).

## Diagnóstico orientado a evidências

1. Leia X-Trace-Id da resposta; em erros tratados, Problem Details contém o mesmo traceId.
2. Busque esse TraceId no log JSON da API. Status, categoria, tipo de exceção e código SQLSTATE (quando houver) ajudam a separar 409, 422, 503, 504 e 500.
3. No trace, compare duração de repository.commit e catalog.lookup; abra os spans catalog.http_attempt e HTTP cliente/servidor para localizar retries/timeouts. O catálogo de mock retorna 503 apenas na primeira consulta GRP-FLAKY após reiniciar.
4. Em PostgreSQL, compare histogramas e saturação do pool; execute o laboratório EXPLAIN para verificar estratégia de leitura, buffers e cardinalidade.
5. Observe latências em várias amostras. Histogramas com buckets fornecem estimativas de percentis; não inferir p95/p99 a partir de uma única requisição. Não há dashboard, alertas distribuídos nem SLO de produção nesta versão.

## Privacidade operacional

Não logar request/response bodies, tokens, senha, hash, chave de idempotência, SQL de usuário, connection string, IDs de propostas como tags de métricas ou códigos de candidatos. O middleware usa a rota parametrizada; nomes de operações e resultados são delimitados. O processor remove tags URL e headers, endereços de cliente e texto SQL; o registro explícito de exceções como ActivityEvent não é habilitado. Não habilitamos tracing de statements Npgsql. O nome do repositorio e o pool são fixos. A API devolve erro interno genérico e categoria no log, permitindo diagnóstico sem stack trace pública. Uma resposta 499 nas métricas significa classificação de cancelamento, não garantia de envio ao cliente.

Logs do próprio sistema/SDK/exportador podem conter dados operacionais; o redator não é garantia universal de DLP. Use apenas dados sintéticos. O collector debug e o exporter Console são para investigação local; ambos podem gerar volume significativo. A saída padrão de logs JSON pode ser misturada a exportação de Console de métricas/traces. Não use debug exporter em produção nem exponha o receptor à internet.

## Exportação

Variável Telemetry__Exporter: none (padrão, sem transmissão), console (para conferir localmente), ou otlp (explicitamente configurado). Para o modo OTLP use endpoint local configurado e o collector em observability/. O SDK consome OTEL_EXPORTER_OTLP_ENDPOINT / OTEL_EXPORTER_OTLP_PROTOCOL e OTEL_METRIC_EXPORT_INTERVAL (ms). Reinicie ambos os processos depois de alterar configuração.

## Referências

- https://opentelemetry.io/docs/languages/dotnet/
- https://opentelemetry.io/docs/collector/install/docker/
- https://www.npgsql.org/doc/diagnostics/metrics.html
- https://www.postgresql.org/docs/current/using-explain.html
