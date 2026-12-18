# Changelog

## Entregas após a v1.9.0

O [resumo final de portfólio](PORTFOLIO.md) reúne as capacidades entregues, os diagramas e as evidências de validação.

- O job **Grafana alerts** validou o webhook local no GitHub Actions. Foram recebidas seis notificações, um `firing` e um `resolved` para cada alerta de latência HTTP, erros 5xx e acúmulo da outbox. Cada par manteve o mesmo `fingerprint`, e os três jobs do workflow manual passaram. [Execução de validação](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798) · [Artefato JSON das seis notificações](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798/artifacts/17228657163)
- O workflow **CotaFlow Operational Rehearsals** executa a carga mista, a restauração PostgreSQL e o ensaio de alertas do Grafana em jobs separados. Para executar, abra **Actions → CotaFlow Operational Rehearsals → Run workflow**, selecione `main` e confirme. Na nova execução, confira **Grafana alerts** e baixe `cotaflow-slo-attempt-<n>` em **Artifacts**. [Comando equivalente pela CLI](../README.md#executar-os-ensaios-manualmente)
- O job **Grafana alerts** induziu 37 respostas HTTP 504. Os alertas de latência, erros HTTP 5xx e acúmulo da outbox dispararam e voltaram ao estado normal com `health: ok`. As taxas acima de 500 ms e de 5xx caíram de 62,62% para 2,44%, e a idade do evento pendente mais antigo caiu de 103,90 s para zero após a drenagem. [Execução aprovada nos três jobs](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50296289817) · [Artefato JSON do Grafana](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50296289817/artifacts/17224959574)
- A carga mista completou 3.061 requisições a 882,67 req/s, com zero erros HTTP. Foram reconciliadas 120 propostas, 120 anexos no LocalStack e 360 entregas consumidas da outbox. [Artefato da carga mista](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17221971500)
- O ensaio PostgreSQL restaurou seis propostas, 18 registros de auditoria e 18 eventos da outbox sem divergências. A restauração levou 0,28 s e a validação após a troca de banco foi concluída em 5,09 s. O worker consumiu um novo evento no banco restaurado. [Artefato da restauração](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17220808805)
- A carga mista e a restauração PostgreSQL passaram na primeira execução manual em 18/12/2026, em runners Ubuntu com Docker Compose e dados sintéticos. [Primeira execução no GitHub Actions](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906)

## 1.9.0

- React e Flutter com login OIDC via Authorization Code e PKCE S256. O React recebe o redirecionamento da SPA, o Flutter Web usa a janela do provedor e o Android usa o navegador do sistema.
- Sessão dos clientes em memória, com expiração, tratamento de 401/403 e saída local. CORS opcional da API de produção restrito às origens HTTPS configuradas.
- Laboratório Keycloak e PostgreSQL para validar os clientes web contra a API real. [Guia OIDC](OIDC.md)
- Validação no Windows com 55 testes .NET, 12 testes React, sete testes Flutter e quatro cenários Playwright de regressão do laboratório. No Edge, o React consultou propostas com os três papéis e o Flutter Web com Auditor.
- No emulador Android 35, o APK debug abriu o formulário do Keycloak no Chrome do sistema, usou PKCE S256, recebeu o callback, consultou uma proposta como Auditor na API de produção e encerrou a sessão local.

## 1.8.0

- Perfil de produção da API com validação de tokens OIDC RS256, escopo e papel, identidade estável na auditoria e login local desabilitado. Exige host explícito, HTTPS e PostgreSQL com `VerifyFull`. [Configuração e roteiro operacional](PRODUCTION.md)
- Cache desabilitado nas respostas da API, proteção contra inclusão em frames e interpretação indevida de tipos, CSP e política de permissões no Nginx. O login de laboratório limita o corpo da requisição.
- Auditoria de dependências transitivas .NET e verificação de severidade no npm incorporadas ao CI. Os jobs de teste do workflow CI/CD fazem checkout sem persistir credenciais.
- Validação local no Windows com build Release sem avisos, 50 testes .NET, 12 testes do frontend e quatro cenários Playwright no Edge, com PostgreSQL e Redis reais. As decisões, trilhas e seis eventos da outbox foram verificados após recriar a pilha.
- O smoke TLS verificou HTTPS, HSTS, PostgreSQL com certificado validado, rejeição de HTTP e desabilitação do login de laboratório no perfil de produção. As consultas de vulnerabilidades do NuGet e npm não retornaram achados nas fontes consultadas.

## 1.7.0

- App Flutter em `mobile/` com login JWT, listagem paginada, filtro de situação, detalhes e logout.
- Sessão em memória, expiração e tratamento de HTTP 401, 403 e 429. O cliente usa os contratos REST existentes. [Guia do app](MOBILE.md)
- Validação no Windows com análise estática limpa, seis testes Flutter, build web, APK debug e fluxo completo no Edge e no emulador Android API 35 contra a API e o PostgreSQL locais.

## 1.6.0

- Laboratório HTTP com volume de dados, concorrência e número de rodadas configuráveis, aquecimento e relatório JSON com vazão, erros, p50, p95 e p99.
- Comparação de consultas de propostas com Redis ativo e em acesso direto ao PostgreSQL. O laboratório mede também timeout e parada do Redis, concorrência idempotente, timeout do catálogo e recuperação após parar o PostgreSQL. [Guia de carga e resiliência](LOAD-TESTS.md)
- A validação local mediu 34.560 consultas HTTP sem erros. A vazão mediana foi de 2.473,49 req/s sem Redis e 2.035,30 req/s com Redis. Os cenários de falha e recuperação passaram.

## 1.5.0

- Cache distribuído opcional com Redis para detalhes e listagens filtradas de propostas, com TTL e métricas de acerto, falta e indisponibilidade.
- Migração 0007 com invalidação por revisão transacional no PostgreSQL. Comandos, auditoria e idempotência continuam consultando o PostgreSQL diretamente.
- Overlay do Docker Compose e teste de integração Redis/PostgreSQL no workflow Full Stack. [Guia do cache](CACHE.md)
- Validação no Windows com build Release sem avisos, 31 testes .NET, 8 testes PostgreSQL, 2 integrações LocalStack, teste de cache distribuído e 4 cenários Playwright com Redis. A migração 0007 foi aplicada duas vezes em banco descartável.

## 1.4.0

- Rotas REST para envio, listagem, download e auditoria de anexos PDF de propostas por papel.
- Adaptador S3 para conteúdo e migração 0006 para metadados, reservas idempotentes e trilha de auditoria no PostgreSQL.
- Upload recuperável após falha entre S3 e PostgreSQL, com chave de objeto estável e verificação de integridade. [Guia de anexos](ATTACHMENTS.md)
- Validação no Windows com build Release sem avisos, 31 testes .NET, 8 testes PostgreSQL, 2 integrações no LocalStack e 4 cenários Playwright. A migração 0006 foi reaplicada no banco descartável.

## 1.3.0

- Transporte SNS/SQS opcional, com publicação pela outbox, deduplicação por `event_id` e confirmação SQS após o commit da inbox e da projeção.
- Retentativas de publicação registradas no PostgreSQL, retentativas de consumo por visibilidade SQS e redrive do broker para uma DLQ validada na inicialização do consumidor.
- Teste de integração com LocalStack no workflow Full Stack. O modo PostgreSQL permanece como padrão e reutiliza a migração 0005. [Guia de mensageria](MESSAGING.md)
- Validação local no Windows com 31 testes .NET, 8 testes de integração PostgreSQL, 4 cenários Playwright e um teste SNS/SQS que verificou o worker hospedado, deduplicação, redrive de consumo e falha terminal de publicação.

## 1.2.0

- Worker local hospedado pela API, com publicação e consumo assíncronos pelo PostgreSQL. A inbox deduplica por evento e a projeção mantém a maior versão consumida por proposta.
- Migração 0005 com fila, inbox, projeção e controle de retentativas por etapa. Falhas usam backoff exponencial limitado e, ao esgotar o orçamento, ficam disponíveis para recuperação manual.
- Métricas e spans OpenTelemetry de publicação e consumo. O smoke da pilha confere seis entregas e duas projeções, inclusive após recriar os contêineres. [Guia operacional](OUTBOX.md)
- Validação no Windows com build Release sem avisos, 31 testes .NET, 8 testes em PostgreSQL 18, 12 testes do frontend e 4 cenários Playwright no Edge. A migração 0005 foi reaplicada e preservou um evento pendente da v1.1.0. A exportação OTLP chegou ao Tempo e ao Prometheus.

## 1.1.0

- Eventos de domínio para criação, submissão, aprovação e rejeição de propostas.
- Migração 0004 e outbox PostgreSQL na mesma transação de proposta, auditoria e idempotência. Replays e operações concorrentes preservam a unicidade por proposta e versão.
- Docker Compose, script local, pipeline e scripts de migração do container AWS atualizados para o novo schema. O adaptador em memória continua disponível para demonstrações e testes.
- Validação no Windows com build Release sem avisos, 31 testes .NET, 5 testes com PostgreSQL 18, 12 testes de frontend e 4 cenários Playwright no Edge. A reaplicação das migrações e a persistência das decisões e da auditoria após recriar a pilha foram verificadas.
- O [guia da outbox](OUTBOX.md) descreve os limites de entrega e as verificações locais.

## 1.0.0

- Overlay Docker Compose para executar frontend, API, catálogo, migrações e PostgreSQL em uma pilha. Nginx serve a SPA e encaminha a API na mesma origem local.
- Validação reproduzível com Playwright sobre a pilha Docker real e conferência das decisões e trilhas de auditoria após recriação dos containers.
- Integração opcional com o monitoramento local por OTLP e guia de execução da release.
- Validação local com 12 testes do frontend, 29 testes .NET, quatro cenários Playwright na pilha Docker e três testes simulados do Terraform. Após recriar os containers, o teste confirmou as propostas e suas trilhas no PostgreSQL. O Prometheus e o Tempo receberam os sinais do fluxo.
- Publicação das três imagens construídas a partir de `v1.0.0` no commit `2592148`. O workflow conferiu os digests no registro e gerou `images.env`. [Execução e artefato no GitHub Actions](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062/artifacts/17102632209)

  | Componente | Tag da imagem no GHCR | Digest verificado |
  |---|---|---|
  | API | `ghcr.io/leomarcordeiro/cotaflow-api:v1.0.0` | `sha256:7e49b1b15f80266fce1c1fa842ad246ba4425ec18f258b233a9387c8d4600898` |
  | Catálogo | `ghcr.io/leomarcordeiro/cotaflow-catalog:v1.0.0` | `sha256:bb30eabef25607b5f5a88f5f3544476650884199281c023ffeb29c2290325513` |
  | Frontend | `ghcr.io/leomarcordeiro/cotaflow-api:frontend-v1.0.0` | `sha256:6e1a83629802801a461f2c1001c4920fc5586186bd52a5d6c517b7ed2e132b42` |

- Validação local sem rebuild com as imagens fixadas pelos três digests. Passaram quatro cenários Playwright no Edge com PostgreSQL, incluindo o fluxo dos três papéis, HTTP 403 e timeout HTTP 504. Após recriar a pilha e reaplicar as migrações, a aprovação, a rejeição e os três eventos de auditoria de cada proposta continuaram disponíveis.

## 0.11.0

- Terraform para uma VPC de laboratório em duas zonas, balanceador HTTPS interno, ECS Fargate privado, RDS PostgreSQL isolado e logs no CloudWatch.
- Imagens auxiliares para conexão TLS com o RDS e migrações em uma tarefa separada, com credenciais injetadas pelo Secrets Manager e permissões limitadas para a conta da aplicação.
- Testes Terraform com provedor AWS simulado, lockfile e instruções de validação e implantação futura.
- Validação local com Terraform 1.13.5 e provedor AWS 6.75.0. A formatação, a validação e os três testes simulados passaram. Em Docker, as duas migrações consecutivas, os privilégios de `cotaflow_app` e o readiness da API com TLS verificado passaram em um PostgreSQL 18 descartável.

## 0.10.0

- Playwright testa os fluxos de Operator, Reviewer e Auditor pela interface e pela API real, incluindo rejeição com motivo, auditoria, HTTP 403 e timeout correlacionado pelo Trace ID.
- Stack local para métricas e traces com OpenTelemetry Collector, Prometheus, Tempo e Grafana. O painel exibe tráfego, p95, erros HTTP, resultados e retentativas do catálogo e saúde da coleta.
- Validação local no Windows com build de produção, 12 testes do frontend e quatro testes Playwright no Edge. O Prometheus recebeu as respostas 403 e 504, e o Tempo registrou 13 spans da API e do catálogo em um único trace de timeout.

## 0.9.0

- Gestão de propostas com cadastro e envio para análise por Operator e aprovação ou rejeição com motivo por Reviewer.
- Detalhes da proposta e trilha de auditoria para Auditor, com autor, papel, mudança de situação, data e versão.
- Integração REST com confirmação de ação, tratamento de erros e reutilização da chave de idempotência em tentativas sem resultado confirmado.
- Validação local no Windows com build de produção e 12 testes automatizados. O smoke no Edge com a API real em memória confirmou cadastro, envio, aprovação, rejeição com motivo e consulta de três eventos pelo Auditor.

## 0.8.0

- Login na API com sessão em memória, encerramento por expiração ou 401 e mensagem de acesso negado para 403.
- Listagem REST paginada, filtro por situação e seleção do tamanho da página.
- Exibição das permissões de Operator, Reviewer e Auditor a partir da sessão autenticada.
- Proxy local do Vite para `/api/` e testes de login, paginação, papéis e erros HTTP.
- Validação local no Windows com build de produção, sete testes automatizados e smoke no Edge com a API real em memória. O smoke confirmou login nos três papéis, paginação, filtro por situação, encerramento da sessão após 401 e resposta 403 da API ao negar auditoria a um Operator.

## 0.7.0

- SPA independente em `frontend/`, com React, Vite e TypeScript e scripts próprios de build e teste.
- Interface de demonstração com propostas fictícias, busca, filtro por situação e tratamento de carregamento, erro e lista vazia.
- Casos de uso e porta de leitura separados da interface e do adaptador em memória. Integração REST autenticada planejada para a v0.8.0.

## 0.6.0

- Imagens separadas da API e do catálogo com Dockerfile multiestágio e execução sem root.
- Docker Compose com volume PostgreSQL dedicado, migrações antes da inicialização da API e verificações de saúde.
- Smoke automatizado do Compose com autenticação, idempotência, auditoria e persistência após recriar os containers.
- GitHub Actions com validação do Compose e entrega das imagens no GHCR por tag, acompanhadas de um pacote de implantação.
- Validação local com build Release sem erros ou avisos, 33 testes aprovados e smoke do Compose aprovado. A proposta persistiu após recriar os containers e reaplicar as migrações.
- Migração das actions de checkout, configuração do SDK .NET e upload de artefatos para Node.js 24. Os jobs `test`, `compose` e `publish` passaram sem avisos de depreciação do Node.js 20. [Execução 49876472813](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/49876472813)
- Imagens `ghcr.io/leomarcordeiro/cotaflow-api:v0.6.0` e `ghcr.io/leomarcordeiro/cotaflow-catalog:v0.6.0` construídas a partir do commit `62bcc64` da tag Git original. A verificação no GHCR confirmou os dois digests registrados no [guia de entrega](DELIVERY.md#validação-da-v060) e no [pacote de implantação](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/49876472813/artifacts/17036351815).

## 0.5.0

- Observability BCL-only e adapter de hosting OpenTelemetry (API e catálogo).
- Logs JSON, X-Trace-Id, diagnóstico por categoria e Problem Details correlacionado.
- Decoradores repository/catalog com métricas e spans; instrumentation por tentativa HTTP; Npgsql metrics.
- Exporter none/console/OTLP e collector local opcional.
- Benchmark EXPLAIN ANALYZE BUFFERS em tabela temporária e guia de interpretação.
- Testes de métricas, spans, redator e correlação. Schema 0001–0003 sem alteração.
- Validação local em 16/12/2026 no Windows. Restore dos 10 projetos e build Release com zero erros e avisos. Passaram 33 testes (24 de domínio, aplicação e adaptadores, 5 HTTP e 4 com PostgreSQL real), sem falhas nem testes ignorados.
- Migrações 0001–0003 executadas em `cotaflow_dev` e `cotaflow_test`. Passaram os smokes de segurança e idempotência, integração com o catálogo e observabilidade.
- Benchmark no PostgreSQL 18.4 com 20.000 e 36.000 registros sintéticos em tabela temporária. A primeira página no plano padrão levou, respectivamente, 0,017 ms e 0,047 ms. Com índices desencorajados, levou 1,297 ms e 2,337 ms. Ambas as execuções terminaram com `ROLLBACK`. A [tabela completa de tempos](PERFORMANCE-LAB.md#resultados-verificados) inclui contagem filtrada e `OFFSET 1000`.
- OpenTelemetry Collector 0.167.0 atualizado para usar `queue_batch` nos fluxos de traces e métricas, com `flush_timeout: 1s`. A revalidação OTLP/gRPC recebeu 13 spans correlacionados ao timeout HTTP 504 e 331 pontos de métricas da API e do catálogo, com zero avisos ou erros do Collector após o reinício.

## 0.4.0

- Porta IGroupCatalog, cliente HTTP resiliente e mock ASP.NET Core independente.
- Timeout por tentativa e orçamento total, retries seletivos, backoff e Retry-After.
- Idempotency-Key obrigatório nos quatro comandos, fingerprint, replay, conflito e snapshot.
- Migration 0003, transação única para proposta/auditoria/idempotência, lock e CAS.
- Testes automatizados de integração simulada, HTTP, concorrência e rollback real.
- Build, migrações, testes e smokes pendentes de execução local.

## 0.3.0

- Login JWT, configuração obrigatória com hashes Identity e chave aleatória.
- RBAC HTTP + aplicação e autenticação com portas de entrada/saída.
- Migration 0002, auditoria atômica, histórico por proposta e readiness atualizado.
- Testes HTTP, testes de autorização no serviço e rollback real em falha de auditoria.
- Smoke autenticado e ferramenta local de provisionamento.
- Build, testes, migrações e CI aguardam execução local.

## 0.2.0

- Novo adapter PostgreSQL via Npgsql 10.0.4; consultas SQL explícitas e parametrizadas.
- Migration 0001 transacional, versionada, bloqueio concorrente e índices.
- Reidratação de aggregate, controle de concorrência por versão no banco.
- Seleção memory/postgres e readiness PostgreSQL.
- Testes reais separados em projeto explícito e guard de banco dedicado.
- CI configurada para serviço PostgreSQL e reaplicação da migration.
- Scripts de migration e verificação de persistência após reinício.
- Laboratório SQL e estudo por analogia Python/Rust.

Aguardando execução de build, unit tests, testes de integração, API e scripts no ambiente .NET/PostgreSQL do usuário. Nenhuma dessas verificações foi executada neste computador.

## 0.1.0

- Fluxo de propostas em memória, REST, arquitetura hexagonal, xUnit, Dockerfile e CI.
