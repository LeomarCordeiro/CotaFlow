# Estudo 01 — do Python e Rust para C#

## Onde começar

Leia nesta ordem:

1. src/CotaFlow.Domain/Proposal.cs
2. tests/CotaFlow.Tests/ProposalTests.cs
3. src/CotaFlow.Application/Ports.cs
4. src/CotaFlow.Application/ProposalService.cs
5. src/CotaFlow.Infrastructure/InMemoryProposalRepository.cs
6. src/CotaFlow.Api/Program.cs

A classe Proposal pode mudar de estado apenas pelos métodos Submit, Approve e Reject. Cada chamada válida produz outro objeto (imutabilidade), enquanto o adapter controla a atualização concorrente.

## Analogias úteis

| C# | Python | Rust |
|---|---|---|
| interface IProposalRepository | Protocol / ABC | trait |
| sealed class | classe (sem equivalência exata de sealed) | struct + impl |
| string? com nullable reference types | str ou None | Option<String> |
| enum ProposalStatus | Enum | enum |
| Task<Proposal> e async/await | coroutine com async/await | Future / async |
| CancellationToken | mecanismo de cancelamento (por exemplo asyncio) | token de cancelamento de runtime/biblioteca |
| DI no Program.cs | container/composição explícita | construção e injeção de implementações de trait |

## Exercícios

1. Encontre o ponto que impede aprovar antes de enviar. Execute o teste correspondente.
2. Crie um teste que tente enviar duas vezes a mesma proposta. A segunda ação deve falhar.
3. Crie uma proposta com código inválido e confira a resposta HTTP 400.
4. Rejeite uma proposta enviada e tente aprová-la; observe o HTTP 409.
5. Explique por que Application não referencia Infrastructure e por que Domain não deve importar ASP.NET Core.

Só avance ao PostgreSQL após obter build e testes verdes e compreender a relação entre entidade, portas, caso de uso e adapters.

## Evidência de aprendizagem

Salve o resultado de dotnet --info, dotnet build, dotnet test e scripts/smoke.ps1. Compare o comportamento observado com o contrato. Não publique qualquer segredo ou informação pessoal.
