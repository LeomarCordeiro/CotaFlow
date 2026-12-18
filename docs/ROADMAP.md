# Roadmap de aprendizagem e portfólio

O roadmap organiza entregas verificáveis de engenharia backend em C#/.NET e a evolução para uma aplicação full stack.

| Versão | Capacidade demonstrável | Evidência exigida |
|---|---|---|
| 0.1 | Regras de estado, REST, DI, interfaces, adapter em memória, testes, CI inicial, Dockerfile | build, xUnit e smoke local |
| 0.2 | PostgreSQL, modelagem, consultas parametrizadas, migrations, índice, paginação e persistência após restart | teste de integração com DB, migration e relatório SQL |
| 0.3 | Autenticação real, autorização por papel, erros HTTP padronizados, configuração segura e trilha de auditoria | testes 401/403, auditoria, revisão de ameaças |
| 0.4 | Integração HTTP externa fictícia, timeouts, cancelamento, retry seguro, idempotência, testes de falhas | integração com servidor de teste, replay seguro |
| 0.5 | Diagnóstico e desempenho: logs estruturados, métricas, health checks de dependências, análise de consulta | evidências de consulta e diagnóstico |
| 0.6 | CI/CD GitHub Actions: build, testes, imagem, artefato e entrega controlada de ambiente de demonstração | pipeline executado e histórico de PRs |
| 0.7.0 | SPA independente em `frontend/` com React, Vite e TypeScript | build próprio e estrutura de interface, casos de uso e adaptadores |
| 0.8.0 | Autenticação, apresentação de ações por papel e integração REST | login, listagem paginada e tratamento de 401/403 |
| 0.9.0 | Dashboard, gestão de propostas e auditoria | demonstração de criação, submissão, decisão e consulta de histórico |
| 0.10.0 | Testes ponta a ponta e monitoramento | fluxos automatizados por papel e diagnóstico operacional |
| 0.11.0 | AWS e Terraform em laboratório | infraestrutura reproduzível e demonstração |
| 1.0.0 | Release full stack documentada | [execução integrada e validação local](RELEASE-1.0.md) |
| 1.1.0 | Eventos de propostas e Transactional Outbox no PostgreSQL | [atomicidade, concorrência, replay e migração](OUTBOX.md) |
| 1.2.0 | Worker local, publicação e consumo assíncrono | [deduplicação, retentativas, recuperação e sinais OTLP](OUTBOX.md) |
| 1.3.0 | Adaptadores SNS e SQS opcionais | [validação local da entrega, deduplicação e DLQ](MESSAGING.md) |
| 1.4.0 | Anexos de propostas via API e Amazon S3 | [papéis, recuperação de upload e auditoria com LocalStack](ATTACHMENTS.md) |
| 1.5.0 | Cache distribuído com Redis | [acertos entre instâncias, invalidação e fallback](CACHE.md) |
| 1.6.0 | Testes de carga e resiliência | [comparação com e sem Redis e recuperação de falhas](LOAD-TESTS.md) |
| 1.7.0 | App Flutter para consulta de propostas | [login, filtros, paginação e detalhes pela API](MOBILE.md) |
| 1.8.0 | Reforço de segurança e preparação para produção | [perfil OIDC e HTTPS, testes de rejeição e roteiro operacional](PRODUCTION.md) |
| 1.9.0 | Login OIDC no React e no Flutter | [clientes públicos com PKCE e consulta no perfil de produção da API](OIDC.md) |

A v0.6.0 entregou Docker Compose e o pipeline GitHub Actions. A v0.7.0 introduziu a SPA com dados fictícios. A v0.8.0 acrescentou login, consulta paginada pela API e tratamento de 401/403. A v0.9.0 acrescentou gestão de propostas e trilha de auditoria por papel. A v0.10.0 entregou os testes ponta a ponta e o monitoramento local. A v0.11.0 acrescenta a [infraestrutura AWS declarada em Terraform](AWS.md), validada localmente com um provedor simulado.

## Evolução full stack

O frontend em `frontend/` e a API em `src/` serão aplicações independentes dentro do mesmo repositório. Os componentes React chamarão casos de uso que acessam o backend por adaptadores REST. O .NET continuará responsável pelas regras de negócio, pela autorização e pelo acesso ao PostgreSQL.

A interface apresentará as ações permitidas para cada papel. Operator poderá criar e enviar propostas, Reviewer poderá aprovar ou rejeitar, e Auditor poderá consultar o histórico. A API validará as permissões em cada operação.

O app Flutter em `mobile/` oferece ações por papel, além de filtros, paginação e detalhes. A [simulação operacional local](SIMULATION.md) usa Python para reproduzir uma carteira sintética e verificar recuperação e consistência após falha de consumo.

O [cenário de carga mista](MIXED-LOAD.md) mede consultas, gravações, anexos e processamento da outbox na mesma janela de execução.

O [ensaio de restauração PostgreSQL](RECOVERY.md) verifica a integridade do backup e a retomada da API e do worker em um banco recuperado.

## Aderência à vaga

- C#/.NET e POO/SOLID: regras de domínio encapsuladas, contratos de portas, DI e testes.
- REST: endpoints com 201/200/400/404/409; rotas e DTOs.
- Bancos de dados: preparar interface existente para adapter PostgreSQL na v0.2.
- Git, revisão e pull requests: usar um branch por incremento, abrir PR explicando critérios de aceitação, registrar a revisão de IA e revisão humana.
- Testes: separar domínio, aplicação, persistência e testes HTTP.
- CI/CD: executar CI desde o primeiro commit e evoluir entrega posteriormente.
- Segurança, observabilidade e cloud: não alegar recursos antes de implementá-los e testá-los.
- Consórcios: contexto fictício de estudo, não experiência profissional ou expertise regulatória.
