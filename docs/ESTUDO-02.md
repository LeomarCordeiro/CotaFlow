# Estudo 02 — Adapters PostgreSQL e SQL explícito

## Objetivo

Acrescentar persistência funcional sem reescrever os casos de uso. A interface IProposalRepository permanece idêntica à v0.1. Uma implementação em memória e outra em PostgreSQL podem ser selecionadas no ponto de composição (Program.cs).

## Leitura orientada

1. migrations/0001_initial.sql: tabela, constraints, tipos PostgreSQL e índices.
2. Domain/Proposal.cs: Rehydrate restaura identidade, estado e versão de uma entidade.
3. Infrastructure/PostgresProposalRepository.cs: comandos parametrizados e NpgsqlDataSource.
4. Api/Program.cs: seleção do adapter via configuração e injeção de dependência.
5. tests/CotaFlow.PostgresTests/PostgresRepositoryTests.cs: testes reais de persistência e concorrência.

## Analogias com Python e Rust

| C# / Npgsql | Python (psycopg) | Rust (sqlx ou tokio-postgres) |
|---|---|---|
| NpgsqlDataSource | pool de conexões | PgPool / pool |
| NpgsqlCommand | cursor.execute | query/bind |
| await using | async with | RAII/Drop |
| interface IProposalRepository | Protocol/ABC | trait |
| BeginTransactionAsync | transaction() | begin().await |
| ExecuteNonQueryAsync | rowcount | rows_affected |

Os parâmetros impedem que valores do usuário sejam interpretados como SQL. A cláusula WHERE no UPDATE implementa compare-and-swap e verifica a versão dentro do banco.

## Exercícios

1. Explique por que o domínio precisa de Rehydrate em vez de chamar Create ao ler a tabela.
2. Confira os índices com as consultas do SQL-LAB.
3. Execute a migration duas vezes e confirme que version 1 aparece uma única vez.
4. Execute os testes reais com o banco dedicado cotaflow_test.
5. Rode o smoke de persistência: crie, pare o processo da API, reinicie e consulte a mesma proposta.
6. Explique por que a contagem e a página usam uma transação com RepeatableRead.

## Critérios de aceitação

- Build e testes unitários verdes.
- Migration aplicada duas vezes sem falha nem duplicação.
- Testes PostgreSQL reais verdes (não são ignorados por falta de configuração).
- /health informa postgres; /health/ready retorna 200 somente com o schema disponível.
- Smoke HTTP passa.
- Smoke de persistência passa após parar e reiniciar de fato a API.
- Modo memory continua funcionando sem o banco.
