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

## SLOs e alertas operacionais

O painel **CotaFlow · Operação** mostra os SLOs de laboratório em uma janela móvel de 24 h. Para HTTP, o denominador inclui respostas 2xx, 3xx e 5xx das rotas `/api/v1/`. Sondas de saúde, rotas sem correspondência, cancelamentos e respostas 4xx ficam fora dessa população.

| Sinal | SLO em 24 h | Condição do alerta |
| --- | --- | --- |
| Latência HTTP | Pelo menos 99% das respostas em até 500 ms | Mais de 5% acima de 500 ms nos últimos 2 min |
| Erros HTTP | Pelo menos 99,9% das respostas sem HTTP 5xx | Mais de 5% de respostas HTTP 5xx nos últimos 2 min |
| Outbox | Em pelo menos 99% das amostras válidas, o evento ativo mais antigo aguarda publicação por no máximo 60 s | O evento pendente mais antigo aguarda há mais de 60 s |

O Grafana avalia as três regras a cada 10 s e exige que a condição dure 30 s para disparar. Os alertas HTTP exigem uma estimativa de pelo menos 10 requisições elegíveis nos últimos 2 min e voltam ao normal se o tráfego ficar abaixo desse mínimo. No painel, a janela de 24 h representa os dados disponíveis no Prometheus. Um stack novo ainda não tem 24 h de observações. [Funções de consulta do Prometheus](https://prometheus.io/docs/prometheus/latest/querying/functions/)

Com PostgreSQL e `Telemetry__Exporter=otlp`, a API mede a idade e o número de eventos ativos a cada 5 s, independentemente do worker. A medida inclui retentativas agendadas, exclui eventos terminais e cobre a etapa de publicação da outbox. Amostras com 30 s ou mais são descartadas e a falta de amostras recentes aparece como **No Data** na regra da outbox. Uma coleta válida sem eventos pendentes retorna zero.

Em **Alerting → Alert rules → CotaFlow**, consulte o estado das regras provisionadas. Em uma pilha já iniciada, rode `docker compose -f observability/monitoring.compose.yaml up -d` para aplicar o volume das regras e `docker compose -f observability/monitoring.compose.yaml restart grafana prometheus` para recarregar os arquivos. [Provisionamento de alertas por arquivo no Grafana](https://grafana.com/docs/grafana/latest/alerting/set-up/provision-alerting-resources/file-provisioning/)

### Receber notificações no webhook local

Ao subir o Compose de monitoramento, o Grafana provisiona o ponto de contato **CotaFlow Webhook Local** e envia notificações dos três alertas para `http://alert-webhook:8080/grafana/alerts`. O receptor compartilha uma rede privada do Compose com o Grafana e registra nome do alerta, estado, identificador (`fingerprint`) e horário de recebimento. As notificações de recuperação usam `resolved`. [Webhook do Grafana](https://grafana.com/docs/grafana/latest/alerting/configure-notifications/manage-contact-points/integrations/webhook-notifier/)

Para acompanhar as notificações recebidas, consulte os logs do receptor.

```powershell
docker compose -f observability/monitoring.compose.yaml logs -f --no-log-prefix alert-webhook
```

### Ensaiar disparo e recuperação

Com Python 3.10+, .NET 10 e Docker Compose, execute na raiz do repositório.

```powershell
python -B scripts/test-slo-alerts.py
```

Para executar no GitHub, abra **Actions → CotaFlow Operational Rehearsals → Run workflow**. O job **Grafana alerts** roda em um runner separado. Em **Artifacts**, baixe `cotaflow-slo-attempt-<n>` para obter o relatório JSON com os estados do Grafana e os recebimentos no webhook. [Abrir o workflow manual](https://github.com/LeomarCordeiro/CotaFlow/actions/workflows/operational-rehearsals.yml)

O ensaio inicia uma pilha descartável com credenciais geradas e portas locais `16483` (API), `16300` (Grafana), `16909` (Prometheus), `16317` e `16318` (OTLP). Ele provoca HTTP 504 com o catálogo simulado, adia a publicação de um evento no PostgreSQL isolado e espera o webhook receber `firing` para os três alertas. Depois libera a publicação, confirma o consumo e envia tráfego saudável até os alertas voltarem ao normal. O ensaio exige uma notificação `resolved` para cada `fingerprint` que disparou. O relatório `.local/cotaflow-slo-*.json` registra os estados do Grafana, os valores do Prometheus e os recebimentos no webhook.

Na execução local de 18/12/2026, os três alertas passaram de `inactive` para `firing` e voltaram a `inactive` com `health: ok`. Com 37 respostas HTTP 504 induzidas, a proporção de respostas acima de 500 ms e a de erros 5xx atingiram 64,82% na amostra registrada em `firing`. Na recuperação, ambas estavam em 3,72%. O evento mais antigo foi observado com 101,40 s de espera durante o alerta. Após a publicação e o consumo, sua idade retornou a zero. Evidência local em `.local/cotaflow-slo-1b4f854cf4b8.json`.

No ensaio local com webhook em 18/12/2026, o receptor confirmou um par `firing` e `resolved` para cada alerta, com o mesmo `fingerprint` nas duas entregas. O ensaio induziu 36 respostas HTTP 504 e confirmou o consumo do evento represado. Horários em UTC, registrados em `.local/cotaflow-slo-0fd5df5b4884.json`.

| Alerta | Recebimento de `firing` | Recebimento de `resolved` |
| --- | --- | --- |
| Latência HTTP | 13:03:13 | 13:05:53 |
| Erros HTTP 5xx | 13:03:11 | 13:05:51 |
| Acúmulo da outbox | 13:04:06 | 13:04:36 |
