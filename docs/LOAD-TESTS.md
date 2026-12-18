# Laboratório de carga e resiliência

A [carga mista concorrente](MIXED-LOAD.md) mede também gravações, anexos e processamento da outbox. Este laboratório mede o perfil de consulta com e sem Redis.

Execute na raiz com Docker Desktop, Node.js 24 ou posterior, .NET SDK 10 e PowerShell 7. O script cria um projeto Compose descartável, prepara as contas localmente, semeia o PostgreSQL e escreve um relatório JSON em `.local/cotaflow-load-*.json`. A API fica em loopback e os contêineres e volumes do teste são removidos ao final.

```powershell
pwsh -NoProfile -File scripts/test-load.ps1
```

Os parâmetros são `-Port`, `-Rows`, `-Workers`, `-OperationsPerWorker` e `-Rounds`. O gerador se conecta apenas ao endereço IPv4 de loopback e as falhas são aplicadas somente aos serviços do projeto descartável criado pelo script.

O workflow Full Stack roda uma versão reduzida com 10 mil propostas, oito clientes e uma rodada por configuração. A aprovação do pipeline depende da correção das respostas e da recuperação das dependências. As medições de desempenho publicadas abaixo vêm do laboratório Windows.

## Metodologia

- 50 mil propostas sintéticas, divididas igualmente entre os quatro estados.
- Três rodadas por configuração, alternando a ordem. Cada configuração usa a mesma imagem da API, o mesmo banco e os mesmos parâmetros. A API é recriada e recebe 480 requisições de aquecimento antes de cada amostra. Redis fica na rede interna nas duas configurações. No cenário sem cache, a API acessa apenas o PostgreSQL.
- Cada amostra padrão usa 16 clientes com 360 operações cada, em um conjunto repetido de detalhes por ID e listagens filtradas, com proporção aproximada de 30% e 70%. A taxa atingida é de um teste de concorrência fixa, sem um alvo de requisições por segundo.
- O cronômetro inclui o envio HTTP, a resposta e a leitura do JSON no cliente. Login e aquecimento ficam fora da amostra. O relatório inclui erros, latência p50/p95/p99, vazão e contadores Redis incluindo o aquecimento.
- O worker da outbox e os anexos ficam desativados no laboratório para isolar a carga de consulta. As contas e os dados são descartáveis. As rodadas passam somente com respostas corretas e sem erro HTTP nos cenários de consulta.

## Falhas controladas

| Cenário | Verificação |
| --- | --- |
| Redis pausa por 5 segundos | Consultas continuam respondendo com payload válido via PostgreSQL. O relatório registra a latência sob timeout |
| Redis parado | Consultas continuam disponíveis, e a API lê a versão atual após uma gravação |
| Oito criações simultâneas com a mesma chave | Uma proposta criada, sete replays e uma trilha consistente após submeter |
| Catálogo lento | Criação responde HTTP 504 e a proposta do timeout não é persistida |
| PostgreSQL parado | Readiness e consulta autenticada respondem HTTP 503 |
| Redis e PostgreSQL restaurados | A proposta criada durante a falha do Redis continua consultável como submetida |

Os resultados representam este laboratório, sua concorrência e seu conjunto quente de consultas. A revisão transacional de cache continua sendo lida no PostgreSQL. O teste não mede capacidade máxima, distribuição real de tráfego nem os custos de transporte e replicação de uma implantação em nuvem.

## Resultados registrados

Execução de 17/12/2026 no Windows local com 20 CPUs lógicas, Docker Engine 29.9.3, Node.js 26.13.0, PostgreSQL 18.7 e Redis 8.4.10. Foram 34.560 consultas HTTP medidas nas seis amostras, com zero erros. As métricas abaixo são medianas das três rodadas de cada configuração. O relatório bruto foi gravado em `.local/cotaflow-load-990ddffe8c06.json`.

| Métrica | Sem Redis | Com Redis |
| --- | ---: | ---: |
| Vazão em req/s | 2.473,49 | 2.035,30 |
| p50 geral em ms | 6,083 | 7,394 |
| p95 geral em ms | 10,849 | 12,602 |
| p99 geral em ms | 14,075 | 15,725 |
| p95 de listagem em ms | 11,204 | 12,700 |
| p95 de detalhe em ms | 9,724 | 12,019 |

Com Redis, a vazão foi 17,7% menor neste perfil. O servidor Redis registrou 18.607 acertos incluindo o aquecimento. Cada acerto ainda requer a consulta da revisão ao PostgreSQL e a leitura ao Redis. O benchmark mediu o efeito total do cache sem atribuir tempos individuais a essas etapas.

Com o Redis em pausa, passaram 64 consultas, com p95 de 858,28 ms. Com o Redis parado, passaram 320, com p95 de 53,16 ms. O cenário de escrita produziu sete replays para as oito requisições concorrentes e o catálogo lento retornou 504 em cerca de 2,58 s. Após restaurar o Redis, o contador de acertos avançou durante uma leitura da proposta submetida.

Durante a parada do PostgreSQL, a consulta autenticada e a readiness retornaram 503. Após iniciar o banco, a readiness voltou em 3,876 s e a mesma proposta foi encontrada no estado esperado.
