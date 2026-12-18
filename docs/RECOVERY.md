# Ensaio local de restauração PostgreSQL

Com Docker Desktop, Python 3.10 ou superior e o SDK .NET do projeto, execute na raiz do repositório:

```powershell
python -B scripts/restore-rehearsal.py
```

Use `--port` se a porta local `16482` estiver ocupada e `--proposals` para ajustar a amostra de 2 a 100 propostas. O script cria uma pilha Compose com nome e volume próprios e usa credenciais aleatórias. Ao terminar, remove os containers e o volume do ensaio. Os arquivos `.dump` e `.json` ficam em `.local/`, ignorado pelo Git.

No GitHub, use **Actions → CotaFlow Operational Rehearsals → Run workflow**. A execução manual roda o ensaio com seis propostas e executa a [carga mista](MIXED-LOAD.md) em outro runner. O relatório JSON fica no artefato `cotaflow-recovery-attempt-<n>` quando o script o gera. O dump permanece no runner descartável.

O ensaio cria propostas sintéticas pela API, alterna aprovações e rejeições e aguarda o consumo da outbox. Em seguida, grava um dump completo no formato custom do PostgreSQL e exporta o arquivo para o host. Uma nova proposta é gravada depois do backup para demonstrar o ponto de corte. A API é parada, o arquivo exportado é importado em `cotaflow_recovered` com `pg_restore --exit-on-error --single-transaction`, e as linhas capturadas antes do backup são comparadas com as linhas restauradas.

Após reiniciar a API com a conexão para o banco recuperado, o ensaio valida detalhes e históricos autenticados, repete as chaves idempotentes de criação e confere que o estado restaurado permanece igual. A proposta criada após o backup retorna HTTP 404 no banco recuperado. Uma gravação nova precisa produzir um evento consumido pelo worker nesse mesmo banco.

## Evidência local

Execução em 18/12/2026, Windows com Docker Desktop e PostgreSQL 18. O relatório `cotaflow-recovery-60324143d9b5.json` registrou seis propostas, seis projeções e 18 linhas em cada conjunto de auditoria, outbox, fila, inbox e idempotência. Também conferiu sete registros de migração e a revisão do cache. A comparação terminou sem divergências.

| Medida | Resultado |
| --- | ---: |
| Tamanho do dump | 34.473 bytes |
| Dump e cópia para o host | 0,79 s |
| Criação do banco, cópia do arquivo e restauração | 1,27 s |
| Do início do dump à confirmação da gravação posterior | 0,82 s |
| Da confirmação da gravação posterior à conclusão das verificações na API restaurada | 8,92 s |

O banco de origem e o de destino usam a mesma instância descartável do PostgreSQL. Os tempos medem o exercício com dados sintéticos. Uma avaliação de RPO e RTO de produção precisa usar volumes representativos, infraestrutura de destino e os mecanismos de retenção e recuperação do ambiente. Este exercício cobre o dump lógico do PostgreSQL. PITR por WAL, recuperação de arquivos S3 e operação na AWS ficam fora do escopo do ensaio.
