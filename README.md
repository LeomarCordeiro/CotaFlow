# CotaFlow — v1.9.0

Projeto de portfólio C# 14/.NET 10, workflow fictício de propostas de consórcio. Somente dados sintéticos. Não é um sistema financeiro, cálculo de crédito nem implementação regulatória.

## Ensaios operacionais no GitHub Actions

A primeira execução manual aprovou a carga mista e a restauração PostgreSQL. A execução com o ensaio do Grafana aprovou os três jobs. Cada ensaio usou um runner Ubuntu separado, Docker Compose e dados sintéticos. [Primeira execução](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906) · [Execução com Grafana](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50296289817)

| Ensaio | Resultado no GitHub Actions | Artefato JSON |
|---|---|---|
| [Carga mista](docs/MIXED-LOAD.md) | 3.061 requisições em 3,468 s, com 882,67 req/s e zero erros HTTP. A reconciliação confirmou 120 propostas, 120 anexos no LocalStack e 360 eventos consumidos. | [cotaflow-mixed-attempt-1](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17221971500) |
| [Restauração PostgreSQL](docs/RECOVERY.md) | 6 propostas restauradas sem divergências, com 18 registros de auditoria e 18 eventos da outbox. A restauração levou 0,28 s e a troca de banco com validação da API levou 5,09 s. O worker consumiu um novo evento após a troca. | [cotaflow-recovery-attempt-1](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50286671906/artifacts/17220808805) |
| [Alertas do Grafana](docs/MONITORING.md#ensaiar-disparo-e-recuperação) | Os três alertas dispararam e voltaram ao estado normal. Com 37 respostas HTTP 504 induzidas, 62,62% das respostas na janela avaliada excederam 500 ms e 62,62% retornaram 5xx. Na recuperação, ambas as taxas caíram para 2,44%. A idade do evento mais antigo na outbox caiu de 103,90 s para zero após a drenagem. | [cotaflow-slo-attempt-1](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50296289817/artifacts/17224959574) |
| [Webhook local do Grafana](docs/MONITORING.md#receber-notificações-no-webhook-local) | Seis notificações recebidas. Os alertas de latência HTTP, erros 5xx e acúmulo da outbox entregaram, cada um, um `firing` e um `resolved` com o mesmo `fingerprint`. Os três jobs passaram na [execução manual](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798). | [JSON com as seis notificações](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50301588798/artifacts/17228657163) |

### Executar os ensaios manualmente

Em **Actions**, abra **CotaFlow Operational Rehearsals**, clique em **Run workflow**, selecione `main` e confirme. [Abrir o workflow](https://github.com/LeomarCordeiro/CotaFlow/actions/workflows/operational-rehearsals.yml)

O comando abaixo faz o mesmo pela CLI do GitHub.

```powershell
gh workflow run operational-rehearsals.yml --repo LeomarCordeiro/CotaFlow --ref main
```

Na página da execução, confira o job **Grafana alerts** e baixe `cotaflow-slo-attempt-<n>` em **Artifacts**. O campo `webhook` do JSON registra as notificações, os identificadores e os horários de recebimento em UTC. Os demais relatórios ficam em `cotaflow-mixed-attempt-<n>` e `cotaflow-recovery-attempt-<n>`. O dump PostgreSQL fica no runner descartável, e o ensaio de anexos usa LocalStack.

## Novidades da v1.9.0

- Login OIDC com Authorization Code e PKCE no React e no Flutter Android e Web.
- Integração com a API no perfil de produção, com tokens em memória e origens HTTPS explícitas para clientes web. [Configuração e laboratório OIDC](docs/OIDC.md)

## Novidades da v1.8.0

- Perfil de produção da API com tokens de um provedor OIDC, HTTPS obrigatório, host explícito e proxy confiável configurável.
- Respostas privadas sem cache, cabeçalhos de proteção da interface web e auditoria de dependências .NET e npm no CI.
- O Compose local usa o login de laboratório por padrão. Configuração, verificação e limites do perfil endurecido estão no [guia de produção](docs/PRODUCTION.md).

## Novidades da v1.7.0

- Cliente Flutter independente em `mobile/` para login e consulta de propostas, com filtro por situação, paginação e detalhes.
- O app usa a API REST existente e mantém a sessão em memória. [Como executar e testar no Android ou pré-visualizar na web](docs/MOBILE.md)

## Novidades da v1.6.0

- Laboratório HTTP de carga com dados sintéticos, tráfego autenticado e comparação de latência e vazão com Redis ligado e desligado.
- Cenários de resiliência com Redis lento e parado, catálogo lento, gravações concorrentes e recuperação do PostgreSQL. [Metodologia e resultados](docs/LOAD-TESTS.md)

## Novidades da v1.5.0

- Cache Redis opcional para consultas de propostas por ID e listagens paginadas. Cada alteração confirmada invalida a geração anterior em todas as instâncias.
- A migração `0007` mantém a revisão do cache no PostgreSQL. Quando Redis fica indisponível, as consultas continuam no PostgreSQL. [Configuração e garantias do cache](docs/CACHE.md)

## Novidades da v1.4.0

- A API aceita anexos PDF de propostas em um bucket S3 privado. Operator envia, Operator e Reviewer baixam, e Auditor consulta a trilha de uploads e downloads.
- A migração `0006` armazena metadados e auditoria no PostgreSQL. O recurso é habilitado por configuração e tem teste de integração com LocalStack. [Guia de anexos](docs/ATTACHMENTS.md)

## Novidades da v1.3.0

- O worker aceita SNS/SQS como transporte opcional. O PostgreSQL segue como padrão e armazena a outbox, a inbox e a projeção nos dois modos.
- O consumo SQS confirma a mensagem após o commit. Entregas repetidas com o mesmo ID não alteram a projeção de novo. Mensagens que esgotam o limite de recebimentos seguem para a DLQ do SQS.
- O laboratório usa LocalStack e PostgreSQL descartáveis. O schema continua na migração `0005`, e os contratos REST seguem compatíveis. [Configuração e validação de SNS/SQS](docs/MESSAGING.md)

Para subir a v1.6.0 a partir do código deste checkout, configure as credenciais de laboratório no mesmo terminal e execute `docker compose -f compose.yaml -f compose.fullstack.yaml up --build --wait`. O endpoint `/health` informa a versão do backend. [Configuração das credenciais](docs/RELEASE-1.0.md#execução-local)

## Executar a v1.0.0 publicada

O [guia da release full stack](docs/RELEASE-1.0.md) traz os comandos para subir frontend, API, catálogo e PostgreSQL juntos, criar as contas de laboratório e validar o fluxo. A aplicação usa uma única origem local por padrão em [127.0.0.1:5173](http://127.0.0.1:5173).

### Imagens da v1.0.0 verificadas no GHCR

O [workflow de entrega](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062) testou as três imagens antes da publicação e conferiu os digests no GHCR. As imagens foram construídas a partir da tag Git `v1.0.0`, no commit `2592148`.

| Componente | Tag da imagem no GHCR | Digest verificado |
|---|---|---|
| API | `ghcr.io/leomarcordeiro/cotaflow-api:v1.0.0` | `sha256:7e49b1b15f80266fce1c1fa842ad246ba4425ec18f258b233a9387c8d4600898` |
| Catálogo | `ghcr.io/leomarcordeiro/cotaflow-catalog:v1.0.0` | `sha256:bb30eabef25607b5f5a88f5f3544476650884199281c023ffeb29c2290325513` |
| Frontend | `ghcr.io/leomarcordeiro/cotaflow-api:frontend-v1.0.0` | `sha256:6e1a83629802801a461f2c1001c4920fc5586186bd52a5d6c517b7ed2e132b42` |

O frontend tem imagem e digest próprios sob uma tag separada no pacote `cotaflow-api`. Baixe o [artefato com o arquivo `images.env`](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062/artifacts/17102632209). Depois de configurar as credenciais conforme o guia, execute na raiz:

```powershell
docker compose --env-file images.env -f compose.yaml -f compose.fullstack.yaml up --no-build --pull always --wait
```

Na validação local sem rebuild, confirmei os digests e a revisão OCI dos containers em execução. Os quatro cenários Playwright passaram no Edge com PostgreSQL. O fluxo cobriu criação e envio pelo Operator, aprovação e rejeição pelo Reviewer, histórico pelo Auditor, HTTP 403 para uma ação proibida e HTTP 504 por timeout do catálogo. As decisões e os três eventos de auditoria de cada proposta permaneceram no PostgreSQL após recriar os containers com o mesmo volume e reaplicar as migrações.

## Novidades da v0.11

- Infraestrutura de laboratório em Terraform com ALB HTTPS interno, API e catálogo em ECS Fargate, PostgreSQL no RDS e logs no CloudWatch.
- Migração executada em tarefa separada e credenciais injetadas pelo Secrets Manager. A aplicação acessa o RDS com TLS verificado e com uma conta de privilégios limitados.
- Validação local com provedor AWS simulado. O [guia de infraestrutura AWS](docs/AWS.md) descreve como repetir a validação sem provisionamento e quais etapas exigiriam autorização para implantar.

## Novidades da v0.10

- Suíte Playwright com login e fluxo real de Operator, Reviewer e Auditor, incluindo negativas de acesso e timeout do catálogo.
- Monitoramento local com OpenTelemetry Collector, Prometheus, Tempo e um painel Grafana para tráfego, latência, erros e retentativas.
- O [guia de testes e monitoramento](docs/MONITORING.md) descreve como executar a suíte e consultar métricas e traces.

## Novidades da v0.6

- Docker Compose inicia PostgreSQL, aplica as migrações e sobe o catálogo e a API. O banco usa um volume dedicado e a API é publicada em loopback.
- GitHub Actions executa build, testes .NET, testes PostgreSQL e smoke do Compose. A tag `v0.6.0` aciona a publicação das imagens verificadas no GHCR e gera um pacote Compose para implantação controlada.
- Consulte o [guia de execução e entrega](docs/DELIVERY.md) para configurar o ambiente, executar o smoke e usar as imagens publicadas.

### Validação da v0.6.0

O build Release local passou sem erros ou avisos, com 29 testes da solução e quatro testes com PostgreSQL real aprovados. No Docker Desktop, o smoke confirmou a autenticação, a idempotência, a auditoria e a recuperação da proposta aprovada após recriar os containers e reaplicar as migrações.

Na [execução 49876472813 do GitHub Actions](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/49876472813), os jobs `test`, `compose` e `publish` concluíram com sucesso. O workflow na `main` passou a usar Node.js 24 com `actions/checkout@v6.0.0`, `actions/setup-dotnet@v5.0.0` e `actions/upload-artifact@v6.0.0`. A execução registrou zero avisos de depreciação do Node.js 20. A tag Git `v0.6.0` aponta para o commit original `62bcc64`, usado para construir as imagens.

O job de publicação consultou diretamente o GHCR após o push e confirmou que os digests das imagens coincidem com os do [pacote Compose de implantação](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/49876472813/artifacts/17036351815).

| Imagem publicada | Digest verificado no GHCR |
|---|---|
| `ghcr.io/leomarcordeiro/cotaflow-api:v0.6.0` | `sha256:41f4ebacf5afd9d298250408e139bfa6087e97a4256394657244566571eefecb` |
| `ghcr.io/leomarcordeiro/cotaflow-catalog:v0.6.0` | `sha256:b444ceb0e875d5b3d2fbfe888676a80918bc743c3c7eae0c5871437775bf6f3e` |

## Novidades da v0.5

- Logs JSON estruturados e X-Trace-Id correlacionado aos erros e traces.
- Instrumentação OpenTelemetry em API e catálogo, spans de repositório e tentativas, métricas BCL de HTTP, persistência, catálogo, idempotência e falhas.
- Configuração Console ou OTLP local; collector opcional Docker, exportação desativada por padrão.
- Npgsql metrics com nome fixo de datasource e sem tracing de SQL bruto.
- Laboratório PostgreSQL EXPLAIN ANALYZE, BUFFERS em tabela temporária, sem alteração dos dados permanentes.
- Testes de emissões de métricas, spans, sanitização e correlação HTTP.
- Sem novas migrations: schema v0.4 permanece (0001–0003).

## Novidades anteriores (v0.4)

- Porta de saída IGroupCatalog; adapter HttpGroupCatalog (HttpClientFactory) consulta serviço externo HTTP GET antes da criação de proposta.
- Mock de catálogo ASP.NET Core separado, com grupos fictícios abertos/fechados, 404, falha transitória 503 e resposta lenta.
- Timeout por tentativa de 750 ms, orçamento total de 3 s, até duas novas tentativas seletivas; backoff 100/200 ms e respeito ao Retry-After dentro do orçamento. Cancelamento do cliente é propagado; sem retry automático de escrita externa.
- Idempotency-Key UUID obrigatório nos quatro comandos de alteração. Replay por sujeito autenticado e chave, fingerprint SHA-256 de ação e valores canônicos, snapshot da resposta original.
- Proposta + auditoria + registro de idempotência no mesmo commit PostgreSQL (ou mesma região crítica memory).
- Migration 0003, testes HTTP, handler de catálogo simulado, testes PostgreSQL concorrentes e rollback, smokes.

## 1 — Build e testes no host

Abra a raiz no Codex ou no VS Code. Utilize SDK e runtime .NET 10 atualizados.

```powershell
dotnet --list-sdks
dotnet restore CotaFlow.slnx
dotnet build CotaFlow.slnx
dotnet test CotaFlow.slnx
```

Os testes HTTP usam um catálogo injetado, e os testes do cliente HTTP usam HttpMessageHandler simulado. Não precisam de rede externa nem de servidor do mock. Execute com Storage__Provider ausente ou memory.

Na validação local de 16/12/2026, no Windows, o restore dos 10 projetos da solução e o build em Release passaram com zero erros e avisos. Foram aprovados **33 testes automatizados**, sem falhas nem testes ignorados.

| Suíte | Testes aprovados |
|---|---:|
| Domínio, aplicação e adaptadores | 24 |
| HTTP automatizado | 5 |
| Integração com PostgreSQL real | 4 |

As migrações 0001–0003 executaram com sucesso em `cotaflow_dev` e `cotaflow_test`, na instância dedicada da porta 55432. Os smokes de segurança e idempotência, integração com o catálogo e observabilidade também passaram.

## 2 — PostgreSQL

Preserve os bancos dedicados cotaflow_dev e cotaflow_test. Se ainda não existem, crie role/bancos dedicados (ver docs/SECURITY.md e v0.3); nunca reutilize banco de outro projeto.

```powershell
.\scripts\migrate.ps1 -Database cotaflow_dev
.\scripts\migrate.ps1 -Database cotaflow_dev
.\scripts\migrate.ps1 -Database cotaflow_test
```

O script aplica as migrações 0001 a 0007. A reaplicação usa o histórico do schema e é segura no banco dedicado. Se a política restringe scripts, execute `psql -v ON_ERROR_STOP=1 -f` para cada arquivo na ordem, indicando o banco dedicado.

```powershell
$secret = Read-Host "Connection string cotaflow_test" -AsSecureString
$env:COTAFLOW_TEST_DATABASE_URL = [System.Net.NetworkCredential]::new("", $secret).Password
Remove-Variable secret
dotnet test tests/CotaFlow.PostgresTests/CotaFlow.PostgresTests.csproj --verbosity normal
Remove-Item Env:COTAFLOW_TEST_DATABASE_URL
```

Connection string Npgsql: Host=127.0.0.1;Port=5432;Database=cotaflow_test;Username=cotaflow_lab;Password=SUA_SENHA. O teste exige nome cotaflow_test ou cotaflow_test_*. Limpa exclusivamente registros criados pelo teste. Não publica credenciais.

## 3 — Configurar observabilidade

Em **cada terminal** que iniciará a API ou catálogo, escolha console (sem Docker):

```powershell
$env:Telemetry__Exporter = "console"
$env:OTEL_METRIC_EXPORT_INTERVAL = "5000"
```

Ou para exportação OTLP local, inicie o collector uma vez em um terminal separado:

```powershell
docker compose -f observability/compose.yaml up -d
```

Em cada terminal de aplicação:

```powershell
$env:Telemetry__Exporter = "otlp"
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://127.0.0.1:4317"
$env:OTEL_EXPORTER_OTLP_PROTOCOL = "grpc"
$env:OTEL_METRIC_EXPORT_INTERVAL = "5000"
```

Para observar os sinais recebidos, use outro terminal: docker compose -f observability/compose.yaml logs -f.

No Collector 0.167.0, os fluxos de traces e métricas usam `queue_batch` com `flush_timeout: 1s`. A configuração substituiu o processador depreciado `batch`. Após validação da configuração e reinício do container, os logs do Collector registraram zero avisos e erros durante o teste.

A API e o catálogo enviaram dados reais via OTLP/gRPC em `127.0.0.1:4317`. O Collector recebeu 13 spans correlacionados ao timeout HTTP 504, com o Trace ID `6dda62a578b7daa26e5e6fd9aa23356e`, e 331 pontos de métricas durante a execução, incluindo HTTP, catálogo, repositório, Npgsql e runtime .NET. A evidência local está em `.local/collector-v05-queue-batch.txt`.

O collector é opcional; não é necessário para compilar ou executar testes unitários. Modo none é o padrão e não transmite dados. O collector debug é apenas local. Os logs são JSON no stdout; console exporter pode misturar sua própria saída de traces e métricas. Os logs não são enviados via OTLP nesta versão.

## 4 — Inicie o catálogo externo de laboratório

Terminal 1:

```powershell
dotnet run --project tools/CotaFlow.GroupCatalog.Mock -- --urls http://127.0.0.1:5081
```

Teste: Invoke-RestMethod http://127.0.0.1:5081/api/v1/groups/GRP-DEMO.
O mock é um segundo sistema real via HTTP, não uma administradora de consórcios.
GRP-FLAKY devolve 503 somente na primeira solicitação após inicialização; GRP-CLOSED retorna acceptsProposals=false, GRP-MISSING retorna 404, GRP-SLOW atrasa por 10 s. Não exponha na internet.

## 5 — API autenticada

Terminal 2:

```powershell
.\scripts\configure-auth.ps1
$env:Catalog__BaseUrl = "http://127.0.0.1:5081/"
$env:Storage__Provider = "postgres"
$secret = Read-Host "Connection string cotaflow_dev" -AsSecureString
$env:ConnectionStrings__CotaFlow = [System.Net.NetworkCredential]::new("", $secret).Password
Remove-Variable secret
dotnet run --project src/CotaFlow.Api -- --urls http://127.0.0.1:5080
```

O configure-auth exige terminal interativo, gera chave JWT e hashes locais de três senhas: operator, reviewer, auditor. Se o Codex não oferecer input interativo, execute em PowerShell interativo. Modo memory continua disponível; requer autenticação e catálogo também. A v0.4 não contém segredos padrão. Preserve a configuração da v0.3 ou gere nova chave; tokens antigos perdem validade quando a chave muda.

## 6 — Smokes

Terminal 3 (certifique-se de que o catálogo e a API estão em execução):

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
(Invoke-WebRequest http://127.0.0.1:5080/health/ready -UseBasicParsing).StatusCode
.\scripts\smoke.ps1
.\scripts\smoke-integration.ps1
.\scripts\smoke-observability.ps1
```

O login admite seis tentativas por IP por minuto. Aguarde quando executar repetidamente. Para provar o retry com GRP-FLAKY, reinicie de fato o catálogo antes do smoke de integração; a primeira tentativa será 503. Os demais casos testam 422/504. O teste unitário do HttpMessageHandler também verifica o número de chamadas (503 seguido de 200).

Para PostgreSQL:

```powershell
.\scripts\smoke-persistence.ps1 -Mode create
```

Pare de fato a API (Ctrl+C no terminal 2), reinicie com o mesmo ambiente e rode:

```powershell
.\scripts\smoke-persistence.ps1 -Mode verify
```

Para uma prova adicional, pare o catálogo antes de verify: a criação já gravada deve ser reproduzida pelo registro persistente sem consultar o catálogo novamente. Inicie-o novamente para novas propostas. O JSON .local de evidência não contém credenciais.

## 7 — Contrato HTTP

| Método | Rota | Papel | Idempotency-Key |
|---|---|---|---|
| GET | /health, /health/ready | público | não |
| POST | /api/v1/auth/login | público | não |
| POST | /api/v1/proposals | Operator | obrigatório |
| GET | /api/v1/proposals, /{id} | todos autenticados | não |
| POST | /api/v1/proposals/{id}/submit | Operator | obrigatório |
| POST | /api/v1/proposals/{id}/approve ou /reject | Reviewer | obrigatório |
| GET | /api/v1/proposals/{id}/audit | Auditor | não |

Cada comando lógico recebe UUID novo. Se houver timeout, perda de resposta ou retry do cliente, reenvie o mesmo UUID e os mesmos valores. Replay retorna o status HTTP original (201 criação, 200 alteração), snapshot original e Idempotency-Replayed: true. Um novo commit retorna false. Repetir a chave após uma mudança posterior NÃO retorna o estado atual: consulte o GET para isso.

Chave ausente ou inválida: 400. Mesma chave+ator, operação ou valores diferentes: 409. Erro de validação, autorização ou integração antes do commit não consome a chave. A chave é isolada pelo sujeito autenticado; não impede duplicidade de negócio com chaves diferentes. A v0.4 não define TTL/limpeza para registros; retenção é indefinida no laboratório. Não inventamos chaves para alterações feitas antes da v0.4.

Respostas do catálogo: 404/fechado → 422; contrato inválido ou erro permanente → 502; falha transitória esgotada → 503; timeout → 504. Nenhuma dessas falhas cria proposta ou evento de sucesso. O readiness atual verifica o banco/schema, não faz chamadas remotas ao catálogo.

## 8 — Segurança e limites

Use o JWT de laboratório em serviços restritos ao loopback. O [perfil de produção](docs/PRODUCTION.md) recebe tokens de um provedor OIDC e exige HTTPS. Mantenha senhas, tokens, hashes e chaves fora dos logs.

A URL do catálogo vem da configuração do serviço. O cliente HTTP aceita HTTPS e os endereços HTTP locais permitidos pelo perfil de laboratório. Redirecionamentos ficam desativados. O mock usa dados fictícios e a consulta GET verifica apenas a disponibilidade do grupo. Chamadas concorrentes com a mesma chave podem repetir GET antes do commit. Uma única transação grava a proposta, a auditoria, a resposta idempotente e o evento da outbox. Circuit breaker, entrega garantida de chamadas externas, TTL da idempotência e controle de quotas distribuídas estão fora do escopo atual.

O [ambiente Compose](docs/DELIVERY.md) conecta a API ao catálogo de demonstração pela rede interna do projeto. O modo de execução no host continua disponível.

## 9 — Laboratório de consultas PostgreSQL

```powershell
.\scripts\benchmark-postgres.ps1 -Database cotaflow_dev -Rows 20000
```

O script gera relatórios `.local/postgres-plans-*.txt`. Na validação com PostgreSQL 18.4, executei o benchmark em `cotaflow_dev` com 20.000 e 36.000 registros sintéticos. As duas execuções usaram tabela temporária e terminaram com `ROLLBACK`.

| Consulta | 20.000 registros | 36.000 registros |
|---|---:|---:|
| Primeira página, plano padrão | 0,017 ms | 0,047 ms |
| Página com `OFFSET 1000`, plano padrão | 0,121 ms | 0,276 ms |
| Contagem filtrada | 1,120 ms | 2,219 ms |
| Primeira página, índices desencorajados | 1,297 ms | 2,337 ms |
| Página com `OFFSET 1000`, índices desencorajados | 1,408 ms | 2,418 ms |

O plano padrão usou `Index Scan` nas consultas paginadas. Com `OFFSET 1000`, o índice produziu 1.020 linhas para devolver 20. A contagem filtrada usou `Seq Scan`. Os valores são tempos de execução de amostras individuais no ambiente local. Os relatórios incluem tempos de planejamento, planos e buffers. Consulte o [guia do laboratório](docs/PERFORMANCE-LAB.md).

- `.local/postgres-plans-20000-20261216-150826.txt`
- `.local/postgres-plans-36000-20261216-150827.txt`

## 10 — Documentação e estado

Leia docs/ESTUDO-05.md, docs/OBSERVABILITY.md e docs/PERFORMANCE-LAB.md, além das guias das versões anteriores. A arquitetura hexagonal, RBAC e auditoria foram preservados, com evolução deliberada do contrato de escrita para atomicidade da idempotência.

A v0.5.0 passou na validação local de build, testes, migrações, smokes, benchmarks PostgreSQL e recebimento OTLP/gRPC pelo Collector.

## 11 — Frontend independente

O **CotaFlow Web v1.0.0** é uma SPA em `frontend/`, com React, Vite e TypeScript. Ela usa a API CotaFlow para login, consulta paginada, gestão de propostas e auditoria. A outbox da API v1.1.0 é interna ao backend e preserva o contrato REST.

Inicie a API com o [Compose na porta 15082](docs/DELIVERY.md#executar-no-windows). Use Node.js 22.22.2+ na linha 22, 24.15.0+ na linha 24, ou 26+. Em outro terminal, a partir da raiz do repositório, execute:

```powershell
Set-Location frontend
npm.cmd ci
npm.cmd test
npm.cmd run build
npm.cmd run dev
```

Abra a URL exibida pelo Vite e entre com `operator`, `reviewer` ou `auditor` e a senha configurada para o papel. O Vite encaminha `/api/` para `http://127.0.0.1:15082` durante desenvolvimento e preview. Para outra porta, ajuste `$env:COTAFLOW_API_TARGET` antes de iniciar o servidor. Em Linux ou macOS, use `npm` no lugar de `npm.cmd`.

O token fica em memória. Recarregar a página, sair, expirar o token ou receber 401 numa consulta exige novo login. Um 403 informa a restrição e preserva a sessão. A API continua responsável por verificar o token e autorizar cada ação. O build gera `frontend/dist/`. Para servir esses arquivos fora do Vite, encaminhe `/api/` para a API no mesmo domínio.

| Papel | Fluxo na interface |
|---|---|
| Operator | Cria uma proposta em **Nova proposta** e envia rascunhos para análise pela tela de detalhes. O catálogo de laboratório aceita o grupo `GRP-DEMO`. |
| Reviewer | Abre uma proposta em análise e confirma a aprovação ou informa um motivo para rejeitá-la. |
| Auditor | Abre uma proposta e consulta os eventos, o responsável, a situação anterior e a nova, a data e a versão. |

Em caso de falha de rede ou timeout, use **Tentar novamente** no formulário aberto para reenviar o comando com os mesmos dados e a mesma chave de idempotência. Depois de uma operação confirmada, a interface recarrega a proposta e a lista pela API.

| Camada | Responsabilidade |
|---|---|
| `domain/` | Tipos das propostas e situações |
| `application/` | Contratos de sessão, consultas, comandos e permissões por papel |
| `infrastructure/` | Adaptador REST com Bearer token e chave de idempotência nos comandos |
| `presentation/` | Login, lista paginada, formulários de gestão, detalhes e histórico |
| `composition/` | Conecta o adaptador REST à interface e inicializa o React |

O backend continua responsável pelas regras de negócio, pela autorização e pelo acesso ao PostgreSQL. Consulte o [roadmap de evolução full stack](docs/ROADMAP.md#evolução-full-stack).
