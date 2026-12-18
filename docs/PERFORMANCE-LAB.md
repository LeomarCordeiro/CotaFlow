# Laboratório de desempenho PostgreSQL

## Objetivo

Medir o comportamento real da consulta paginada e da contagem utilizadas pelo adapter, comparando o plano escolhido pelo otimizador com um cenário em que index scans são desencorajados. Não se apresenta ganho numérico hipotético como resultado verificado.

## Executar

Banco dedicado CotaFlow com migrations aplicadas, psql no PATH:

```powershell
.\scripts\benchmark-postgres.ps1 -Database cotaflow_dev -Rows 20000
```

O programa guarda o relatório .local/postgres-plans-*.txt. A entrada aceita 1.000–100.000 linhas. A sessão cria tabela temporária que copia a estrutura e índices da tabela proposals, insere exclusivamente dados sintéticos, ANALYZE e EXPLAIN (ANALYZE, BUFFERS, SETTINGS), depois ROLLBACK. Não modifica dados, índices nem configurações persistentes da tabela real. Ainda assim, consome CPU, memória e espaço temporário: use somente no laboratório.

## Evidência e análise

| Plano | Consulta | O que comparar |
|---|---|---|
| A | filtro Approved, ordenação, primeira página | nó Scan, Sort, buffers e Execution Time |
| B | mesma consulta, offset maior | linhas visitadas versus retornadas |
| C | count(*) filtrado | custo total da contagem, possível scan |
| D | A com index scans desencorajados | scan sequencial/sort, buffers e tempo |
| E | B com index scans desencorajados | efeito do offset e ordenação |

Anote Planning Time, Execution Time, estimativas de rows, actual rows, loops e buffers locais/temp. Comparações A × D e B × E devem usar o mesmo dataset. Reexecute várias vezes; compare medianas em condições similares e documente diferenças de cache. O uso de índice depende do otimizador, distribuição, tamanho, seletividade, custo e cache. SET LOCAL enable_indexscan/enable_indexonlyscan/enable_bitmapscan=off desencoraja planos, não é garantia absoluta de exclusão. Não recomendamos aplicar essas configurações à API. A tabela temporária não representa concorrência e I/O de produção.

O EXPLAIN ANALYZE executa a consulta. Aqui todos os EXPLAIN são SELECT na tabela temporária. Não extrapole para UPDATE/DELETE sem compreender suas consequências.

## Próxima investigação

O índice (status, created_at DESC, id) favorece filtro e ordenação. A paginação por OFFSET pode percorrer muitos resultados. Investigue keyset pagination numa versão futura, somente após ter os planos reais.

## Resultados verificados

O ensaio local da v0.5.0 usou PostgreSQL 18.4, tabelas temporárias com dados sintéticos e `ROLLBACK` ao final de cada execução.

| Consulta | 20.000 registros | 36.000 registros |
| --- | ---: | ---: |
| Primeira página, plano padrão | 0,017 ms | 0,047 ms |
| Página com `OFFSET 1000`, plano padrão | 0,121 ms | 0,276 ms |
| Contagem filtrada | 1,120 ms | 2,219 ms |
| Primeira página, índices desencorajados | 1,297 ms | 2,337 ms |
| Página com `OFFSET 1000`, índices desencorajados | 1,408 ms | 2,418 ms |

O plano padrão usou `Index Scan` nas páginas. Com `OFFSET 1000`, o índice percorreu 1.020 linhas para devolver 20. A contagem filtrada usou `Seq Scan`. Os tempos correspondem a amostras individuais e os relatórios locais incluem planejamento, buffers e planos completos.
