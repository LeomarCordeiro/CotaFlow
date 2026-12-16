# Estudo 03 — Identidade, autorização e auditoria

## Leitura orientada

1. Application/Security.cs: OperationActor, ILoginUseCase, ICredentialVerifier, IAccessTokenIssuer e evento.
2. Api/AuthSettings.cs e JwtSecurityAdapters.cs: configuração, PasswordHasher e emissão JWT.
3. Api/Program.cs: middleware e políticas.
4. Application/ProposalService.cs: autorização explícita dentro dos casos de uso.
5. migrations/0002_proposal_audit.sql: FK e unicidade do evento por versão.
6. Infrastructure/PostgresProposalRepository.cs: transação da alteração e auditoria.
7. tests/CotaFlow.Api.Tests/SecurityHttpTests.cs e testes PostgreSQL.

## Conceitos em C#

| C# | Python | Rust |
|---|---|---|
| ClaimsPrincipal | identidade/requisição autenticada | contexto de autenticacão de middleware |
| interface ICredentialVerifier | Protocol | trait |
| enum ActorRole | Enum | enum |
| record ProposalAuditEntry | dataclass(frozen=True) | struct imutável por convenção |
| switch expression | match | match |
| await using | async with | RAII + async |

## Exercícios

1. Explique a diferença entre 401 e 403, e execute os testes HTTP correspondentes.
2. Mostre por que o backend não aceita papel enviado em JSON pelo cliente.
3. Explique por que a alteração e a auditoria devem participar da mesma transação.
4. Rode Audit_insert_failure_rolls_back_proposal_update e verifique que não houve alteração parcial.
5. Rode o smoke com três papéis. Atente que um Reviewer não cria propostas, e um Operator não aprova.
6. Consulte a tabela de auditoria via SQL-LAB; a sequência deve acompanhar a versão e nunca incluir credenciais.

## Portfólio

Registre evidências do build, dos testes HTTP, dos testes PostgreSQL reais e do smoke. Não compartilhe token, chave, senha ou hash. Declare competências de laboratório, não experiência profissional no segmento.
