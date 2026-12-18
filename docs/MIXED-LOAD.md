# Carga mista concorrente

Execute da raiz com Python 3.10+, .NET 10 e Docker Compose. O laboratório sobe PostgreSQL, catálogo, API e LocalStack S3 em um projeto descartável. A API fica em loopback e a mensageria usa a fila PostgreSQL com o worker ativo. Use `--port` se a porta `16481` estiver ocupada.

```powershell
python scripts/mixed-load.py --seed 2026 --proposals 120 --writers 8 --readers 8 --payload-kib 64
```

No GitHub, abra **Actions → CotaFlow Operational Rehearsals → Run workflow**. A execução manual roda este cenário com os parâmetros padrão acima e também executa o [ensaio de restauração](RECOVERY.md), em runners separados. Na página da execução, baixe `cotaflow-mixed-attempt-<n>` em **Artifacts** para obter o relatório JSON. O upload também é tentado se o ensaio falhar e publica o relatório que o script conseguiu gerar.

Cada executor de fluxo cria uma proposta, envia um PDF sintético, submete a proposta, registra a decisão como Reviewer, baixa e confere os bytes do anexo e consulta o detalhe e a auditoria como Auditor. Os leitores listam propostas continuamente durante os fluxos, alternando entre listagem geral e filtros por situação. O total de leituras varia com o tempo de processamento. A semente fixa os dados e as decisões. A API gera os identificadores e horários persistidos.

## Medição e aceite

- A medição HTTP inclui a conexão, o processamento e a leitura do corpo. Login, preparação, aquecimento e consultas de reconciliação ficam fora da janela. O cliente Python abre uma conexão por requisição.
- O relatório em `.local/cotaflow-mixed-*.json` inclui contagem por status HTTP, vazão do cliente e p50/p95/p99 por operação. A latência da outbox mede do horário do evento até publicar e consumir. O relatório registra quantos eventos foram consumidos antes da última auditoria de download e quanto tempo levou a verificação final de drenagem após a carga. A verificação inclui a chamada ao PostgreSQL e, se necessário, o intervalo de polling.
- O script confere estados finais, versões, trilhas, eventos publicados e consumidos, projeções, reservas concluídas, checksums, auditoria de anexos e inventário S3. Divergências fazem a execução falhar.
- Os resultados descrevem a pilha local e o cliente Python. Redis fica fora deste cenário. Para medir o cache isoladamente, use o [laboratório de consultas](LOAD-TESTS.md).

## Resultado local

No Windows, com PostgreSQL 18.7, LocalStack 4.14.0 e API 1.9.0, a execução com oito executores de fluxo e oito leitores completou 2.819 requisições em 3,043 s, com vazão de 926,28 req/s e zero erros HTTP. Foram 1.979 listagens e 120 execuções de cada uma das sete operações do fluxo. A carga fez um aquecimento de listagem. Os primeiros usos do catálogo e do S3 ficaram na janela medida.

| Operação | p50 (ms) | p95 (ms) | p99 (ms) |
| --- | ---: | ---: | ---: |
| Listagem | 8,04 | 14,55 | 23,43 |
| Criação | 16,82 | 822,19 | 1.005,02 |
| Envio do PDF | 21,52 | 304,95 | 320,14 |
| Submissão | 15,34 | 25,64 | 37,04 |
| Decisão | 15,38 | 24,88 | 30,61 |
| Download do PDF | 16,92 | 54,04 | 74,17 |
| Detalhe | 8,09 | 12,43 | 18,69 |
| Auditoria da proposta | 8,79 | 18,53 | 23,11 |
| Evento até publicação | 200,39 | 493,30 | 623,08 |
| Evento até consumo | 357,53 | 680,00 | 1.117,96 |

Dos 360 eventos, 352 foram consumidos antes do último download. A primeira verificação pós-carga encontrou 356 consumidos e o script confirmou a drenagem completa em 717,67 ms, incluindo a consulta e o polling. A reconciliação verificou 120 propostas, 360 registros de auditoria de propostas, 360 eventos em cada etapa, 120 projeções, 120 anexos e objetos S3 e 240 registros de auditoria de anexos. Nenhuma divergência foi registrada.
