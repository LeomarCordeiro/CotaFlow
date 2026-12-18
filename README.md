# CotaFlow

CotaFlow é um projeto de portfólio que simula a gestão de propostas de consórcio, do cadastro à decisão auditada. A API usa C# e .NET 10 com arquitetura hexagonal. O frontend React e o app Flutter consomem a mesma API. Os dados e o catálogo do laboratório são sintéticos.

[Apresentação e diagramas Mermaid](docs/PORTFOLIO.md) · [Como executar](docs/RELEASE-1.0.md#execução-local) · [Histórico de entregas](docs/CHANGELOG.md)

## O que foi implementado

- **Gestão por papel.** Operator cria e envia propostas para análise. Reviewer aprova ou rejeita com motivo. Auditor consulta o histórico. Os três podem consultar propostas, e a API autoriza cada operação.
- **Dados e processamento assíncrono.** PostgreSQL guarda propostas, auditoria, idempotência e eventos da outbox na mesma transação. O worker publica e consome com retentativas e deduplicação. Redis, S3 e SNS/SQS são opcionais, com os adaptadores AWS exercitados no LocalStack.
- **Web, mobile e identidade.** React com Vite e TypeScript, Flutter para Android e web, JWT no laboratório e OIDC com PKCE no perfil com HTTPS. [App Flutter](docs/MOBILE.md) · [Laboratório OIDC](docs/OIDC.md)
- **Operação e entrega.** Docker Compose, GitHub Actions e imagens publicadas no GHCR. OpenTelemetry, Prometheus, Tempo e Grafana para diagnosticar requisições e monitorar latência, erros HTTP e acúmulo da outbox. O webhook local registra disparos e recuperações. [Monitoramento e alertas](docs/MONITORING.md)
- **Infraestrutura declarada.** Terraform para a topologia do backend na AWS. Os testes usaram um provedor simulado, sem provisionamento. [Laboratório AWS](docs/AWS.md)

## Ensaios operacionais no GitHub Actions

| Ensaio | Resultado verificado | Evidência |
|---|---|---|
| [Carga mista](docs/MIXED-LOAD.md) | 3.061 requisições a 882,67 req/s, zero erros HTTP, 120 propostas, 120 anexos e 360 eventos consumidos. | [Relatório JSON](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17221971500) |
| [Restauração PostgreSQL](docs/RECOVERY.md) | Seis propostas restauradas sem divergências em 0,28 s, com retomada do worker confirmada. | [Relatório JSON](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17220808805) |
| [Alertas e webhook do Grafana](docs/MONITORING.md#receber-notificações-no-webhook-local) | Seis notificações recebidas, um `firing` e um `resolved` com o mesmo `fingerprint` por alerta de latência, erros 5xx e acúmulo da outbox. | [Relatório JSON](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798/artifacts/17228657163) |

O CI/CD e o Full Stack passaram no commit de fechamento. O workflow manual também aprovou os três ensaios. Os números medem execuções de laboratório com dados sintéticos. [CI/CD](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50304285520) · [Full Stack](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50304285536) · [Execução dos ensaios](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798)

### Executar os ensaios manualmente

Em **Actions**, abra **CotaFlow Operational Rehearsals**, clique em **Run workflow**, selecione `main` e confirme. [Abrir o workflow](https://github.com/LeomarCordeiro/CotaFlow/actions/workflows/operational-rehearsals.yml)

```powershell
gh workflow run operational-rehearsals.yml --repo LeomarCordeiro/CotaFlow --ref main
```

Na página da execução, baixe os relatórios em **Artifacts**. O job **Grafana alerts** publica `cotaflow-slo-attempt-<n>` com o campo `webhook`, que contém os identificadores e horários das notificações em UTC.

## Executar e demonstrar

Com Docker Desktop, Docker Compose e o SDK .NET 10, prepare as contas e a senha do PostgreSQL conforme o guia. A partir da raiz do projeto, suba a pilha e abra `http://127.0.0.1:5173`. [Credenciais e execução local](docs/RELEASE-1.0.md#execução-local)

```powershell
docker compose -f compose.yaml -f compose.fullstack.yaml up --build --wait
```

Na demonstração, crie duas propostas do grupo `GRP-DEMO` como Operator e envie para análise. Como Reviewer, aprove uma e rejeite a outra. Como Auditor, confira a situação final e os três eventos de cada proposta. [Roteiro e teste reproduzível](docs/RELEASE-1.0.md#fluxo-de-demonstração)

Use a [release v1.0.0](https://github.com/LeomarCordeiro/CotaFlow/releases/tag/v1.0.0) para demonstrar a entrega publicada com imagens fixadas por digest. Use a `main` para demonstrar as capacidades mais recentes. [Imagens e execução sem rebuild](docs/RELEASE-1.0.md#github-actions-e-imagens-no-ghcr)

Para compilar e testar o backend no host, execute na raiz.

```powershell
dotnet restore CotaFlow.slnx
dotnet build CotaFlow.slnx --no-restore
dotnet test CotaFlow.slnx --no-build
```

## Documentação essencial

| Assunto | Documentos |
|---|---|
| Apresentação e arquitetura | [Resumo para portfólio e diagramas](docs/PORTFOLIO.md) · [Roadmap](docs/ROADMAP.md) |
| Clientes e identidade | [Flutter](docs/MOBILE.md) · [OIDC](docs/OIDC.md) · [Perfil de produção](docs/PRODUCTION.md) |
| Integração e persistência | [Exemplos HTTP](docs/requests.http) · [Catálogo e idempotência](docs/INTEGRATION.md) · [Outbox](docs/OUTBOX.md) · [SNS/SQS](docs/MESSAGING.md) · [Anexos](docs/ATTACHMENTS.md) · [Redis](docs/CACHE.md) |
| Operação e entrega | [Release full stack](docs/RELEASE-1.0.md) · [Entrega da v0.6.0](docs/DELIVERY.md) · [Monitoramento e webhook](docs/MONITORING.md) · [Carga e resiliência](docs/LOAD-TESTS.md) · [Laboratório SQL](docs/PERFORMANCE-LAB.md) · [Terraform na AWS](docs/AWS.md) |

[Repositório no GitHub](https://github.com/LeomarCordeiro/CotaFlow) · [Código na main](https://github.com/LeomarCordeiro/CotaFlow/tree/main) · [GitHub Actions](https://github.com/LeomarCordeiro/CotaFlow/actions) · [Tags](https://github.com/LeomarCordeiro/CotaFlow/tags)
