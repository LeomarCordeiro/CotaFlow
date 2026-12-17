using CotaFlow.Domain;

namespace CotaFlow.Application;

// Inbound port: actor is authenticated and key is supplied by the caller.
public interface IProposalUseCases
{
    Task<CommandResult> CreateAsync(OperationActor actor, Guid key, string? groupCode, string? applicantCode, CancellationToken ct);
    Task<Proposal> GetAsync(OperationActor actor, Guid id, CancellationToken ct);
    Task<ProposalPage> ListAsync(OperationActor actor, ProposalStatus? status, int page, int size, CancellationToken ct);
    Task<CommandResult> SubmitAsync(OperationActor actor, Guid key, Guid id, CancellationToken ct);
    Task<CommandResult> ApproveAsync(OperationActor actor, Guid key, Guid id, CancellationToken ct);
    Task<CommandResult> RejectAsync(OperationActor actor, Guid key, Guid id, string? reason, CancellationToken ct);
    Task<IReadOnlyList<ProposalAuditEntry>> GetAuditAsync(OperationActor actor, Guid id, CancellationToken ct);
}

// Mutation, audit and idempotency result are one atomic unit of work.
// The PostgreSQL adapter also records the aggregate's change in its durable outbox.
public interface IProposalRepository : IProposalQueries
{
    Task<CommandResult?> FindReplayAsync(CommandIdentity command, CancellationToken ct);
    Task<CommandResult> CommitAsync(CommandIdentity command, Proposal? expected, Proposal next,
        ProposalAuditEntry audit, CancellationToken ct);
    Task<IReadOnlyList<ProposalAuditEntry>> ReadAuditAsync(Guid id, CancellationToken ct);
}

public interface IProposalQueries
{
    Task<Proposal?> FindAsync(Guid id, CancellationToken ct);
    Task<ProposalPage> ListAsync(ProposalStatus? status, int page, int size, CancellationToken ct);
}

public sealed record ProposalPage(IReadOnlyList<Proposal> Items, int Page, int Size, int Total);

public sealed class ProposalNotFoundException()
    : Exception("Proposta não encontrada.") { }

public sealed class ProposalConflictException()
    : Exception("A proposta foi alterada. Consulte o estado atual e tente novamente.") { }

public sealed class ApplicationValidationException(string message) : Exception(message) { }
