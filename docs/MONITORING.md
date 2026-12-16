# Testes ponta a ponta e monitoramento da v0.10.0

## Testar os papéis com Playwright

Na raiz do repositório, instale as dependências e execute a suíte:

```powershell
npm.cmd --prefix frontend ci
Push-Location frontend
npm.cmd exec -- playwright install chromium
npm.cmd run test:e2e
Pop-Location
```

Se o Edge já estiver instalado, use `$env:COTAFLOW_E2E_BROWSER = 'msedge'` antes de rodar a suíte para usar esse navegador. Em Linux ou macOS, use `npm` no lugar de `npm.cmd`.

O Playwright compila o frontend e inicia instâncias temporárias da API, do catálogo e do Vite em loopback, nas portas 16082, 16081 e 16083. A API usa dados em memória e contas geradas para a execução. O build .NET fica em `frontend/.e2e-artifacts/`, separado dos binários usados pelo ambiente normal. A suíte percorre cadastro, envio, aprovação, rejeição, trilha de auditoria, autorização da API e o HTTP 504 de um catálogo lento. [Documentação do Playwright sobre o ciclo de vida do servidor de teste](https://playwright.dev/docs/test-webserver)

## Subir o stack de monitoramento

Com Docker Desktop em execução, configure a senha de laboratório do Grafana no ambiente do terminal. Em seguida, inicie o stack.

```powershell
$secret = Read-Host 'Senha para o Grafana local' -AsSecureString
$env:COTAFLOW_GRAFANA_PASSWORD = [Net.NetworkCredential]::new('', $secret).Password
docker compose -f observability/monitoring.compose.yaml up -d
```

Abra o [Grafana local](http://127.0.0.1:13000/d/cotaflow-operacional) e entre como `cotaflow` com a senha definida acima. O Prometheus está em [127.0.0.1:19090](http://127.0.0.1:19090). O Collector recebe OTLP/gRPC em `127.0.0.1:14317` e OTLP/HTTP em `127.0.0.1:14318`. O Tempo recebe os traces pela rede interna do Compose. Métricas e traces têm retenção de 24 horas no laboratório. [Provisionamento de fontes e painéis no Grafana](https://grafana.com/docs/grafana/latest/administration/provisioning/)

## Gerar e consultar sinais

No terminal com `COTAFLOW_GRAFANA_PASSWORD` configurada, execute a suíte com OTLP ativo. A verificação aguarda o trace chegar ao Tempo e as métricas chegarem ao Prometheus antes de encerrar os serviços de teste.

```powershell
$env:Telemetry__Exporter = 'otlp'
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://127.0.0.1:14317'
$env:OTEL_EXPORTER_OTLP_PROTOCOL = 'grpc'
$env:OTEL_METRIC_EXPORT_INTERVAL = '1000'
$env:COTAFLOW_MONITORING_VERIFY = '1'
npm.cmd --prefix frontend run test:e2e
```

Você também pode usar essas variáveis nos terminais da API e do catálogo antes de iniciar os serviços normais. O painel **CotaFlow · Operação** mostra requisições por segundo, latência HTTP p95, respostas 4xx/5xx e resultados e retentativas da integração. O indicador **Coleta do Prometheus** reflete o acesso ao endpoint do Collector. Para verificar se a API pode atender requisições, consulte `/health/ready` na porta em que ela está rodando.

Para investigar o timeout, copie o **Trace ID do HTTP 504** impresso pelo Playwright. No Grafana, abra **Explore**, selecione **CotaFlow Tempo**, escolha a consulta por Trace ID e cole o valor. O trace permite comparar a requisição da API com as tentativas no catálogo. Os logs JSON da aplicação também incluem esse identificador.

O stack é local e expõe portas apenas em loopback. Use `docker compose -f observability/monitoring.compose.yaml down` para encerrar os containers e preservar os volumes de métricas e traces.
