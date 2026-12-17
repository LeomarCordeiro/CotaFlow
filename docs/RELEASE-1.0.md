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

Abra [http://127.0.0.1:5173](http://127.0.0.1:5173). Se a porta estiver ocupada, defina `$env:COTAFLOW_WEB_PORT` antes de subir e use essa porta na URL. Nginx serve a SPA e encaminha `/api/` e `/health` pela mesma origem. API, catálogo e PostgreSQL ficam na rede do Compose. As migrações precisam concluir antes de a API iniciar. O endpoint `/health` informa a versão do backend, v0.6.0, e o tipo de armazenamento. [Como o Docker Compose combina os arquivos](https://docs.docker.com/compose/how-tos/multiple-compose-files/merge/)

### Fluxo de demonstração

1. Entre como `operator` e crie duas propostas no grupo `GRP-DEMO` com códigos de candidato fictícios diferentes. Envie ambas para análise e saia.
2. Entre como `reviewer`, aprove a primeira e rejeite a segunda com um motivo fictício. Saia.
3. Entre como `auditor` e abra cada proposta. Confira os três eventos registrados, a situação final e o papel de quem decidiu.

Para encerrar e preservar o banco, execute `docker compose -f compose.yaml -f compose.fullstack.yaml down`. Na próxima execução, use a mesma senha do PostgreSQL para o volume existente.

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

Após o push das três imagens, o job consulta o GHCR e compara os digests publicados. O resumo da execução mostra os resultados e o artefato `cotaflow-v1.0.0-ghcr-digests` fornece um arquivo `images.env` com as referências fixadas por digest. Com as credenciais da seção de execução local já configuradas, use esse arquivo para iniciar a pilha sem rebuild:

```powershell
docker compose --env-file images.env -f compose.yaml -f compose.fullstack.yaml up --no-build --pull always --wait
```

Para baixar pacotes privados, autentique o Docker no GHCR com uma conta que tenha acesso às imagens.

A API e o catálogo usam a tag `v1.0.0` em seus respectivos pacotes. O frontend usa a tag `frontend-v1.0.0` no pacote `ghcr.io/leomarcordeiro/cotaflow-api`, com imagem e digest próprios.
