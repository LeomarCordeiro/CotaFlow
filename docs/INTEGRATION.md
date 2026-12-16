# Integração externa e idempotência — v0.4

## Integração HTTP

Application declara IGroupCatalog. Infrastructure implementa HttpGroupCatalog. API compõe o typed HttpClient por DI, com BaseAddress confiável e limite de resposta de 32 KiB. O mock separado oferece a API GET /api/v1/groups/{code}, com JSON {"code":"GRP-DEMO","acceptsProposals":true}. Nenhuma autenticação externa real foi simulada ou alegada; somente catálogo de leitura fictício.

O adapter usa cancellation tokens encadeados, timeout de 750 ms por tentativa e 3 s total. Até 3 tentativas (1 inicial + 2 retries). Backoff exponencial limitado, Retry-After não ignorado (se não couber no orçamento, devolve falha), sem retry de 401/403, 404 ou respostas JSON incompatíveis. O retry é apenas GET, que não gera efeitos financeiros. Não há jitter/circuit breaker nesta versão. O tamanho, os tempos e tentativas são deliberadamente pequenos para o laboratório, não SLAs de produção.

## Idempotência e sucesso atômico

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant App
    participant Catalog
    participant DB
    Client->>API: POST + Bearer + Idempotency-Key
    API->>App: Validated actor, UUID, typed request
    App->>DB: FindReplay(actor,key)
    alt Already committed
        DB-->>App: Snapshot + fingerprint
        App-->>Client: Original response
    else New request
        opt Create only
            App->>Catalog: GET group (bounded retry)
            Catalog-->>App: Availability
        end
        App->>DB: Begin transaction + lock actor/key
        DB->>DB: Check key again
        DB->>DB: Save aggregate + audit + original snapshot
        DB->>DB: Commit
        App-->>Client: Success
    end
```

O fingerprint contém ação e valores tipados normalizados (códigos trim + uppercase; motivo trim; identificador estável). SHA-256 identifica conteúdos diferentes sem guardar o corpo bruto do request, não é mecanismo de autenticação. A chave é UUID escopada pelo sujeito autenticado; usar o mesmo UUID com outro ator é outro escopo. A resposta contém o snapshot original, não o estado mais recente. A tabela usa PK (actor_subject, idempotency_key) e FK da proposta, e o lock PostgreSQL é transacional; colisões do hash de lock apenas serializam chaves diferentes, pois lookup/PK continuam exatos.

A corrida entre duas chaves distintas usa a versão esperada da proposta como na versão anterior. Se falhar qualquer gravação, o commit não é consolidado. Uma resposta perdida após commit pode ser restituída com o mesmo UUID. A chamada externa GET acontece antes da transação, para não segurar conexões e locks durante a rede; por isso chamadas concorrentes podem repetir a leitura externa. O catálogo apenas informa disponibilidade no instante da consulta, não é reserva transacional.

Idempotência não deduplica propostas por applicant/group quando os UUIDs são diferentes. Também não registra falhas antes/fora do commit, não implementa TTL, não oferece exactly-once entre sistemas e não substitui autorização.

## Referência

A orientação de resiliência HTTP da Microsoft distingue retries em operações seguras de leitura e operações que podem provocar duplicações: https://learn.microsoft.com/dotnet/core/resilience/http-resilience
