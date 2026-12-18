# Simulação operacional local

O laboratório usa Python 3.10+, Docker Compose e o SDK .NET. Execute na raiz do repositório. O script inicia um projeto Compose isolado, aplica as migrações em um volume descartável e publica a API em loopback. As credenciais são geradas para cada execução.

```powershell
python scripts/simulate-operations.py --seed 2026 --proposals 6
```

Use `--port` para escolher outra porta local se a padrão, `16480`, estiver em uso. A mesma semente e o mesmo número de propostas reproduzem os códigos sintéticos, os grupos, a sequência de decisões e as chaves de idempotência. A API gera seus próprios IDs e carimbos de tempo.

O workflow Full Stack executa o cenário de seis propostas com a semente `2026` nas validações de código.

## Cenário

1. Operator cria rascunhos pela API e os submete. O laboratório repete uma criação com a mesma chave e verifica que a API retorna a mesma proposta. Reviewer alterna decisões de aprovação e rejeição de acordo com a carteira gerada. Auditor verifica a trilha. A API deve responder 401 sem token e 403 a uma tentativa de decisão por Auditor.
2. Um gatilho temporário no PostgreSQL rejeita as gravações na inbox do consumidor. As alterações das propostas continuam a ser confirmadas pela API. O laboratório aguarda os eventos atingirem o limite de tentativas e verifica que a inbox está vazia.
3. O laboratório remove o gatilho e reativa os eventos que falharam com o erro induzido. Verifica por proposta os estados, as versões e os papéis na trilha de auditoria. Confere a correspondência entre outbox, fila, inbox e projeção final.
4. O script salva em `.local/cotaflow-sim-*.json` as contagens, as divergências, a latência p50/p95 por operação HTTP e o tempo entre iniciar a recuperação e observar todos os recibos na inbox. O tempo inclui o intervalo de observação por polling. O script encerra o projeto e remove seu volume.

Este cenário mede recuperação de uma falha do consumidor e reprocessamento da fila local. Os números de latência descrevem a execução sequencial no laboratório. Carga mista concorrente e restauração a partir de backup ficam como exercícios separados.

## Validação no Windows

Com a semente `2026`, as seis propostas chegaram a três aprovações e três rejeições. A falha levou 18 eventos ao estado terminal. O reprocessamento recuperou os 18 eventos e preservou seis projeções finais, com zero divergências na reconciliação. A primeira execução observou a recuperação em 312 ms.
