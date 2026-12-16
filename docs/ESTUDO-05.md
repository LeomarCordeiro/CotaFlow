# Estudo 05 — Logs, métricas, traces e desempenho

## Leitura orientada

1. CotaFlow.Observability/AppTelemetry.cs: ActivitySource, Meter, Counter, Histogram.
2. CotaFlow.Observability.Hosting/ObservabilitySetup.cs: SDK, resource, exporters, processor de atributos.
3. RequestTelemetryMiddleware.cs: route template, status, duration e TraceId.
4. CotaFlow.Api/ObservedAdapters.cs: Decorator aplicado às portas.
5. Infrastructure/HttpGroupCatalog.cs: spans por tentativa e retries.
6. scripts/sql/benchmark-postgres.sql: EXPLAIN ANALYZE e índice.

## Analogias

| C# | Python | Rust |
|---|---|---|
| ILogger + JSON console | logging + JSON formatter | tracing + subscriber |
| ActivitySource | opentelemetry.trace | tracing / opentelemetry |
| Meter, Counter, Histogram | opentelemetry.metrics | opentelemetry::metrics |
| Middleware | FastAPI middleware | tower Layer |
| Decorator de porta | wrapper/Protocol | wrapper struct + trait impl |
| EXPLAIN ANALYZE | psycopg SQL | sqlx SQL |

## Exercícios

1. Inicie API e catálogo em modo console ou OTLP local. Execute /health. Encontre TraceId e service.name.
2. Faça uma solicitação autorizada com GRP-SLOW. Observe o 504 e encontre os spans de tentativa no mesmo trace.
3. Reinicie o catálogo e execute GRP-FLAKY. Compare calls, attempts e retries, incluindo eventual espera cancelada.
4. Faça replay de criação com mesma chave e veja a métrica idempotency.results.
5. Rode os testes de telemetria: MeterListener, ActivityListener, processamento de atributos e correlação header/ProblemDetails.
6. Execute benchmark-postgres.ps1, salve os planos e interprete o documento PERFORMANCE-LAB.md.

## Critérios de aceitação

- Build, unitários e HTTP verdes; teste real PostgreSQL verde.
- JSON logs com campos estruturados, status e TraceId, sem credenciais.
- Emissão de traces e métricas por exporter console ou collector OTLP, trace correlacionado entre os dois serviços.
- Smoke de observabilidade 504 e header de correlação.
- EXPLAIN LAB OK com evidências A–E, não com números inventados.
- Regras e contratos do domínio/aplicação continuam os mesmos da v0.4.
