# CotaFlow no portfólio

## Apresentação em 45 segundos

> Desenvolvi o CotaFlow, uma aplicação full stack que simula a gestão de propostas de consórcio. A API em C# e .NET usa arquitetura hexagonal e atende uma interface React e um app Flutter. Modelei a separação entre quem cadastra, quem decide e quem audita. Cada alteração grava a proposta, o histórico e um evento na mesma transação PostgreSQL. Um worker publica os eventos com retentativas, e o Grafana monitora o fluxo. Validei o sistema com testes ponta a ponta, carga concorrente, restauração do banco e um ensaio que confirmou o disparo e a recuperação dos três alertas por webhook.

## O que foi implementado

| Área | Entrega |
| --- | --- |
| Experiência | React, Vite e TypeScript na web. Flutter no Android e na web. Consultas paginadas e fluxos de proposta e auditoria por papel. |
| Backend | API REST ASP.NET Core em C#/.NET 10, domínio com transições explícitas e portas para persistência, catálogo e mensageria. Autorização no HTTP e na aplicação. |
| Identidade | JWT de laboratório e perfil com HTTPS e OIDC. React e Flutter usam Authorization Code com PKCE no laboratório Keycloak. |
| Dados | PostgreSQL com auditoria e idempotência transacionais. Redis opcional com invalidação das consultas. Anexos PDF em S3, exercitados com LocalStack. |
| Eventos | Transactional Outbox, worker assíncrono, inbox para deduplicação, retentativas e tratamento de mensagens esgotadas. Transporte PostgreSQL por padrão e adaptadores SNS/SQS opcionais. |
| Operação | Docker Compose, GitHub Actions e imagens no GHCR. Métricas e traces via OpenTelemetry, Prometheus, Tempo e Grafana. SLOs e alertas de latência, erros HTTP e acúmulo da outbox com webhook local. |
| Infraestrutura | Terraform para a topologia de backend na AWS, validado com provedor simulado. |

## Sistema

```mermaid
flowchart LR
    Clients["React e Flutter"] -->|HTTPS e REST| API["API ASP.NET Core"]
    Clients -.->|OIDC e PKCE| IdP["Provedor de identidade"]
    API -.->|Consulta chaves públicas| IdP
    API --> App["Casos de uso e domínio"]
    App --> Adapters["Portas e adaptadores"]
    Adapters --> DB[("PostgreSQL: propostas, auditoria e outbox")]
    Adapters --> Support["Catálogo fictício, Redis e S3"]
    API -->|Hospeda| Worker["Worker da outbox"]
    Worker --> DB
    Worker -.->|Transporte opcional| Broker["SNS e SQS"]
    API -->|OTLP| Collector["OpenTelemetry Collector"]
    Collector --> Signals["Prometheus e Tempo"]
    Grafana["Grafana"] --> Signals
    Grafana -->|Notificações| Webhook["Webhook local"]
```

Redis e S3 são opcionais. No laboratório, o worker usa o PostgreSQL por padrão e os testes dos adaptadores AWS usam LocalStack. O domínio concentra as transições e a aplicação coordena autorização, catálogo e persistência pelas portas.

## Fluxo da proposta

```mermaid
stateDiagram-v2
    [*] --> Draft: Operator cria
    Draft --> Submitted: Operator envia para análise
    Submitted --> Approved: Reviewer aprova
    Submitted --> Rejected: Reviewer rejeita com motivo
    Approved --> [*]
    Rejected --> [*]
```

Os três papéis consultam propostas. O Auditor consulta o histórico sem alterar o estado. Cada comando bem-sucedido grava a proposta, a auditoria, a resposta idempotente e o evento da outbox no mesmo commit PostgreSQL. A publicação e o consumo acontecem depois, com deduplicação no consumo. [Detalhes da outbox](OUTBOX.md)

## Classes e portas principais

```mermaid
classDiagram
    class IProposalUseCases {
        <<interface>>
    }
    class IProposalRepository {
        <<interface>>
    }
    class ProposalService
    class PostgresProposalRepository
    class Proposal {
        +Id
        +Status
        +Version
        +Submit()
        +Approve()
        +Reject()
    }
    class ProposalAuditEntry
    class ProposalEvent
    IProposalUseCases <|.. ProposalService
    IProposalRepository <|.. PostgresProposalRepository
    ProposalService ..> IProposalRepository
    ProposalService ..> Proposal
    ProposalService ..> ProposalAuditEntry
    Proposal --> "0..1" ProposalEvent : mudança de domínio
```

O desenho mostra o caminho de escrita. A dependência da aplicação é a interface `IProposalRepository`. O adaptador PostgreSQL implementa o commit, e `Proposal` encapsula as transições de estado.

## O que foi validado

| Evidência | Resultado |
| --- | --- |
| Regressão do commit de fechamento | CI/CD aprovou `test` e `compose`. Full Stack aprovou `validate` e `mobile`. [CI/CD](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50304285520) · [Full Stack](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50304285536) |
| Web, mobile e autenticação | Playwright exercitou o fluxo dos papéis com PostgreSQL. A validação OIDC passou no React no Edge, no Flutter Web e no emulador Android, com consulta pela API no perfil de produção. [Histórico da v1.9.0](CHANGELOG.md#190) · [Guia OIDC](OIDC.md) |
| Carga mista no GitHub Actions | 3.061 requisições a 882,67 req/s, sem erros HTTP, com 120 propostas, 120 anexos e 360 eventos consumidos. [Relatório JSON](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17221971500) |
| Restauração PostgreSQL no GitHub Actions | Seis propostas restauradas sem divergências em 0,28 s, com retomada do worker confirmada. [Relatório JSON](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17220808805) |
| Notificações do Grafana no GitHub Actions | Seis entregas ao webhook, um `firing` e um `resolved` por alerta de latência, erros 5xx e acúmulo da outbox. Cada par manteve o mesmo `fingerprint`. [Execução dos três ensaios](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798) · [Relatório JSON](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798/artifacts/17228657163) |
| Entrega da v1.0.0 | Imagens da API, catálogo e frontend publicadas no GHCR. Os três digests foram conferidos e a pilha passou no teste local sem rebuild. [Execução de publicação](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062) · [Guia da release](RELEASE-1.0.md) |

As medições são de laboratório com dados sintéticos. Os testes Terraform usaram um provedor simulado, e a infraestrutura AWS permaneceu sem provisionamento. O projeto representa um fluxo fictício de propostas para demonstração técnica.

## Roteiro de demonstração

**Duração: 3 minutos.** As propostas foram preparadas na pilha local. [Abrir o frontend](http://127.0.0.1:5173) · [Como executar](RELEASE-1.0.md#execução-local)

| Proposta | Estado inicial | Uso na demonstração |
| --- | --- | --- |
| `PORTFOLIO-01` | Aprovada | Histórico pronto para consultar |
| `PORTFOLIO-02` | Rejeitada | Exemplo de rejeição com motivo |
| `PORTFOLIO-03` | Em análise | Reserva para demonstrar uma decisão |
| `PORTFOLIO-04` | Rascunho | Fluxo ao vivo, do envio à auditoria |

1. **Operator · 45 s.** Abra `PORTFOLIO-04`, envie para análise e mostre a mudança de situação. O Operator prepara e envia a proposta.
2. **Reviewer · 45 s.** Troque de conta e aprove `PORTFOLIO-04`. Se quiser mostrar o outro desfecho, abra `PORTFOLIO-02` e mostre o motivo da rejeição.
3. **Auditor · 45 s.** Abra `PORTFOLIO-04` e mostre os eventos de criação, envio e aprovação. Destaque o responsável, o papel e a versão de cada evento. Use `PORTFOLIO-01` se precisar de um histórico já pronto.
4. **Grafana · 45 s.** Vá em **Explore → CotaFlow Tempo**, selecione a busca por **Trace ID** e cole `d053e09fad3a12ee4eddcd3937a4463c`. Mostre o span da API e sua duração. O trace foi gerado por uma consulta autenticada a `PORTFOLIO-04` durante a preparação da demonstração e fica disponível enquanto estiver na retenção local do Tempo. [Abrir o Grafana Explore](http://127.0.0.1:13000/explore)

> A API controla quem pode agir, o PostgreSQL grava a alteração junto com a auditoria e o Grafana permite investigar a execução de uma requisição real.

## Links do GitHub

- [Repositório CotaFlow](https://github.com/LeomarCordeiro/CotaFlow) · [Código na main](https://github.com/LeomarCordeiro/CotaFlow/tree/main) · [GitHub Actions](https://github.com/LeomarCordeiro/CotaFlow/actions)
- [Tag v0.6.0](https://github.com/LeomarCordeiro/CotaFlow/tree/v0.6.0) · [Release full stack v1.0.0](https://github.com/LeomarCordeiro/CotaFlow/releases/tag/v1.0.0) · [Referências das imagens no GHCR](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062/artifacts/17102632209)
