# Cache de consultas de propostas

A API usa Redis como cache opcional de consultas por ID e das primeiras 20 páginas de cada filtro. O filtro de status, a página e o tamanho fazem parte da chave. A consulta por ID armazena apenas propostas existentes. O cache mantém os mesmos dados e permissões da API. Comandos, auditoria, idempotência e anexos leem PostgreSQL diretamente. [Padrão cache-aside com Redis](https://redis.io/docs/latest/develop/use-cases/cache-aside/dotnet/)

## Invalidação

A migração 0007 cria uma revisão compartilhada no PostgreSQL. Um trigger sobre a tabela de propostas atualiza a revisão na mesma transação da escrita. Uma transação abortada ou a repetição de um comando que já foi confirmado preserva a revisão.

Antes de consultar o Redis, a API lê a revisão atual no PostgreSQL. A chave inclui um UUID do banco e essa revisão. Depois da escrita, todas as instâncias deixam de usar a geração anterior. Se uma leitura atrasada gravar no Redis após o commit, usa a chave antiga. O PostgreSQL continua sendo a fonte de verdade, inclusive quando o Redis volta com chaves antigas em memória. O TTL expira essas chaves e limita espaço.

Cada acerto custa uma consulta curta de revisão no PostgreSQL e evita carregar o conteúdo da consulta original. Uma alteração invalida todos os detalhes e listagens para manter a regra simples. A revisão compartilhada serializa brevemente parte das gravações. O custo dessas escolhas depende da relação entre leituras e escritas. Esta versão não inclui benchmark de desempenho.

Redis indisponível ou com erro de leitura/escrita leva a consulta ao PostgreSQL. A disponibilidade do Redis não é requisito de readiness da API. Se o PostgreSQL estiver indisponível, a API não tem como verificar a revisão atual. Use Redis dedicado ou isolado por ambiente. Ao restaurar outro banco a partir de um backup com namespace já usado, troque o namespace sob controle administrativo ou use uma instância Redis separada.

## Docker Compose

Configure as credenciais do laboratório como no guia da release e suba a pilha com o overlay de cache. O Redis do overlay fica na rede interna do Compose e usa memória volátil com limite de 64 MiB. [Configuração das credenciais](RELEASE-1.0.md#execução-local)

```powershell
docker compose -f compose.yaml -f compose.fullstack.yaml -f compose.cache.yaml up --build --wait
```

Ao executar a API diretamente com PostgreSQL, habilite `ProposalCache__Enabled=true` e configure `ConnectionStrings__ProposalRedis` conforme o endpoint do ambiente. Use TLS e autenticação se o Redis estiver fora da rede de laboratório. Mantenha a cadeia de conexão em configuração protegida. O TTL padrão é 60 segundos, ajustável de 1 a 600 por `ProposalCache__TtlSeconds` ou por `COTAFLOW_PROPOSAL_CACHE_TTL_SECONDS` no overlay.

O OpenTelemetry registra `cotaflow.proposal.cache.reads` e `cotaflow.proposal.cache.duration` com os rótulos `operation` e `outcome`. Hits, misses, dados inválidos e indisponibilidade aparecem separadamente. As métricas omitem as chaves e o conteúdo das propostas.

## Validação local

```powershell
pwsh -NoProfile -File scripts/test-cache.ps1
pwsh -NoProfile -File scripts/test-fullstack.ps1 -BrowserChannel msedge -VerifyOutbox -WithRedis
```

O teste de cache usa duas instâncias da API com Redis e PostgreSQL compartilhados, além de uma iniciada com Redis inacessível. Ele verifica acertos distribuídos, filtros, paginação, TTL, invalidação após criação e transições, fallback e retorno do Redis com chaves antigas ainda presentes. Todos os recursos são locais e descartáveis.
