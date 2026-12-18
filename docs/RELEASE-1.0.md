# CotaFlow 1.0.0

## Execução local

Requisitos para iniciar o sistema no Windows. Use Docker Desktop com Compose v2.24.4 ou posterior e o SDK .NET 10 para gerar as credenciais de laboratório. O build do frontend roda no Docker.

Na raiz do projeto, execute os comandos no mesmo terminal. Use uma senha hexadecimal de laboratório para o PostgreSQL e guarde-a para reutilizar o volume.

```powershell
.\scripts\configure-auth.ps1
$secret = Read-Host 'Senha hexadecimal do PostgreSQL local' -AsSecureString
$env:COTAFLOW_DB_PASSWORD = [Net.NetworkCredential]::new('', $secret).Password
Remove-Variable secret
docker compose -f compose.yaml -f compose.fullstack.yaml up --build --wait
Invoke-RestMethod http://127.0.0.1:5173/health
(Invoke-WebRequest http://127.0.0.1:5173/health/ready -UseBasicParsing).StatusCode
```

Abra [http://127.0.0.1:5173](http://127.0.0.1:5173). Se a porta estiver ocupada, defina `$env:COTAFLOW_WEB_PORT` antes de subir e use essa porta na URL. Nginx serve a SPA e encaminha `/api/` e `/health` pela mesma origem. API, catálogo e PostgreSQL ficam na rede do Compose. As migrações precisam concluir antes de a API iniciar. O comando com `--build` compila o checkout atual. O endpoint `/health` informa a versão do backend em execução e o tipo de armazenamento. [Como o Docker Compose combina os arquivos](https://docs.docker.com/compose/how-tos/multiple-compose-files/merge/)

### Fluxo de demonstração

1. Entre como `operator` e crie duas propostas no grupo `GRP-DEMO` com códigos de candidato fictícios diferentes. Envie ambas para análise e saia.
2. Entre como `reviewer`, aprove a primeira e rejeite a segunda com um motivo fictício. Saia.
3. Entre como `auditor` e abra cada proposta. Confira os três eventos registrados, a situação final e o papel de quem decidiu.

Para encerrar e preservar o banco, execute `docker compose -f compose.yaml -f compose.fullstack.yaml down`. Na próxima execução, use a mesma senha do PostgreSQL para o volume existente.

### Desenvolver o frontend com Vite

Inicie a API pelo [Compose de backend](DELIVERY.md#executar-no-windows). Com uma versão do Node.js compatível com `frontend/package.json`, execute em outro terminal a partir da raiz do repositório.

```powershell
npm.cmd --prefix frontend ci
npm.cmd --prefix frontend run dev
```

O Vite encaminha `/api/` para `http://127.0.0.1:15082`. Defina `COTAFLOW_API_TARGET` no ambiente antes de iniciar o Vite se a API estiver em outra porta. Use `npm` no Linux ou macOS.

## Teste reproduzível da release

O teste cria um projeto Compose e um volume temporários, gera contas descartáveis, executa Playwright sobre as imagens da release e depois recria os containers mantendo o volume. Antes de remover os recursos de teste, confere as duas decisões e suas trilhas de auditoria pela API.

```powershell
npm.cmd --prefix frontend ci
pwsh -NoProfile -File scripts/test-fullstack.ps1 -BrowserChannel msedge
```

Com Chromium do Playwright, omita `-BrowserChannel msedge` e instale o navegador conforme o [guia de monitoramento](MONITORING.md#testar-os-papéis-com-playwright). O script usa a porta 16190 por padrão. Use `-Port` se precisar de outra porta livre. A demonstração pode continuar rodando durante o teste.

## Monitoramento opcional

No mesmo terminal, configure `COTAFLOW_GRAFANA_PASSWORD` e suba o stack conforme o [guia de monitoramento](MONITORING.md). No Docker Desktop, use:

```powershell
$env:COTAFLOW_STACK_TELEMETRY = 'otlp'
docker compose -f compose.yaml -f compose.fullstack.yaml up -d --wait
```

O Collector é acessado pelos containers em `http://host.docker.internal:14317`. Se o Docker estiver em outro ambiente, defina `COTAFLOW_STACK_OTLP` como o endpoint OTLP/gRPC acessível aos containers. O [painel Grafana](http://127.0.0.1:13000/d/cotaflow-operacional) mostra o tráfego. Para validar também os sinais do cenário de timeout, acrescente `-VerifyMonitoring` ao comando do teste. Essa opção espera pelo trace da API e do catálogo no Tempo e pelas métricas 403/504 no Prometheus.

A infraestrutura AWS da v0.11.0 continua documentada no [guia AWS](AWS.md) como uma opção de laboratório com Terraform.

## Resultado da validação local

No Windows com Docker Desktop e Edge, passaram o build do frontend, 12 testes do frontend, 29 testes da solução .NET e quatro cenários Playwright sobre Nginx, API, catálogo e PostgreSQL real. O teste recriou a pilha, reaplicou as migrações e confirmou que a aprovação, a rejeição e os três eventos de cada proposta permaneceram no banco. O Prometheus recebeu respostas 403 e 504, e o Tempo recebeu spans da API e do catálogo para o trace `3bb4d5e1140290ddefd0c03d319d3a96`.

Os três testes Terraform com provedor simulado também passaram. A validação ocorreu inteiramente no ambiente local.

## GitHub Actions e imagens no GHCR

O workflow **CotaFlow Full Stack** executa os testes do frontend e o Playwright contra Docker Compose e PostgreSQL em pushes e pull requests da `main`. Na execução manual a partir da `main`, o workflow constrói a API, o catálogo e o frontend com o código da tag `v1.0.0`. O Playwright testa essas mesmas imagens antes da publicação.

O job consultou o GHCR e conferiu os digests das três imagens construídas a partir do commit `2592148`. O artefato `cotaflow-v1.0.0-ghcr-digests` fornece o arquivo `images.env` com as referências fixadas. [Execução de publicação](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062) · [Artefato com `images.env`](https://github.com/LeomarCordeiro/CotaFlow/actions/runs/50024985062/artifacts/17102632209)

| Componente | Tag da imagem no GHCR | Digest verificado |
| --- | --- | --- |
| API | `ghcr.io/leomarcordeiro/cotaflow-api:v1.0.0` | `sha256:7e49b1b15f80266fce1c1fa842ad246ba4425ec18f258b233a9387c8d4600898` |
| Catálogo | `ghcr.io/leomarcordeiro/cotaflow-catalog:v1.0.0` | `sha256:bb30eabef25607b5f5a88f5f3544476650884199281c023ffeb29c2290325513` |
| Frontend | `ghcr.io/leomarcordeiro/cotaflow-api:frontend-v1.0.0` | `sha256:6e1a83629802801a461f2c1001c4920fc5586186bd52a5d6c517b7ed2e132b42` |

Com as credenciais de laboratório configuradas, use `images.env` para iniciar a pilha sem rebuild.

```powershell
docker compose --env-file images.env -f compose.yaml -f compose.fullstack.yaml up --no-build --pull always --wait
```

Para baixar pacotes privados, autentique o Docker no GHCR com uma conta que tenha acesso às imagens.

A validação local sem rebuild conferiu os digests e a revisão OCI dos containers e aprovou os quatro cenários Playwright no Edge com PostgreSQL. As decisões e os três eventos de auditoria de cada proposta permaneceram disponíveis após recriar a pilha com o mesmo volume e reaplicar as migrações.
