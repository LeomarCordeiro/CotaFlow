using CotaFlow.Domain;

namespace CotaFlow.Application;

public sealed class ProposalService(IProposalRepository repository, TimeProvider clock, IGroupCatalog catalog,
    IProposalQueries? queries = null)
    : IProposalUseCases
{
    public async Task<CommandResult> CreateAsync(OperationActor actor, Guid key, string? groupCode,
        string? applicantCode, CancellationToken ct)
    {
        actor.Require(ActorRole.Operator);
        var command = CommandIdentity.Create(actor, key, "create",
            groupCode?.Trim().ToUpperInvariant(), applicantCode?.Trim().ToUpperInvariant());
        if (await repository.FindReplayAsync(command, ct) is { } replay) return replay;

        // Validate domain values before making an external network call.
        var proposal = Proposal.Create(groupCode, applicantCode, clock.GetUtcNow());
        try
        {
            var group = await catalog.FindAsync(proposal.GroupCode, ct);
            if (group is null || !group.AcceptsProposals) throw new GroupUnavailableException();
            if (group.Code != proposal.GroupCode) throw new CatalogException(CatalogFailure.BadResponse);
        }
        catch (Exception ex) when (ex is CatalogException or GroupUnavailableException)
        {
            // A competing request may have completed while this read was in flight.
            if (await repository.FindReplayAsync(command, ct) is { } completed) return completed;
            throw;
        }
        return await repository.CommitAsync(command, null, proposal,
            ProposalAuditEntry.For(actor, null, proposal), ct);
    }

    public async Task<Proposal> GetAsync(OperationActor actor, Guid id, CancellationToken ct)
    {
        actor.Require(ActorRole.Operator, ActorRole.Reviewer, ActorRole.Auditor);
        return await (queries ?? repository).FindAsync(id, ct) ?? throw new ProposalNotFoundException();
    }

    public Task<ProposalPage> ListAsync(OperationActor actor, ProposalStatus? status, int page, int size,
        CancellationToken ct)
    {
        actor.Require(ActorRole.Operator, ActorRole.Reviewer, ActorRole.Auditor);
        if (page is < 1 or > 10_000 || size is < 1 or > 100)
            throw new ApplicationValidationException("page deve ser de 1 a 10000; size, de 1 a 100.");
        return (queries ?? repository).ListAsync(status, page, size, ct);
    }

    public Task<CommandResult> SubmitAsync(OperationActor actor, Guid key, Guid id, CancellationToken ct)
    {
        actor.Require(ActorRole.Operator);
        return UpdateAsync(actor, CommandIdentity.Create(actor, key, "submit", id.ToString("D")), id,
            p => p.Submit(clock.GetUtcNow()), ct);
    }

    public Task<CommandResult> ApproveAsync(OperationActor actor, Guid key, Guid id, CancellationToken ct)
    {
        actor.Require(ActorRole.Reviewer);
        return UpdateAsync(actor, CommandIdentity.Create(actor, key, "approve", id.ToString("D")), id,
            p => p.Approve(clock.GetUtcNow()), ct);
    }

    public Task<CommandResult> RejectAsync(OperationActor actor, Guid key, Guid id, string? reason, CancellationToken ct)
    {
        actor.Require(ActorRole.Reviewer);
        return UpdateAsync(actor, CommandIdentity.Create(actor, key, "reject", id.ToString("D"), reason?.Trim()), id,
            p => p.Reject(reason, clock.GetUtcNow()), ct);
    }

    public async Task<IReadOnlyList<ProposalAuditEntry>> GetAuditAsync(OperationActor actor, Guid id,
        CancellationToken ct)
    {
        actor.Require(ActorRole.Auditor);
        _ = await FindAsync(id, ct);
        return await repository.ReadAuditAsync(id, ct);
    }

    private async Task<Proposal> FindAsync(Guid id, CancellationToken ct) =>
        await repository.FindAsync(id, ct) ?? throw new ProposalNotFoundException();

    private async Task<CommandResult> UpdateAsync(OperationActor actor, CommandIdentity command, Guid id,
        Func<Proposal, Proposal> transition, CancellationToken ct)
    {
        if (await repository.FindReplayAsync(command, ct) is { } replay) return replay;
        Proposal current;
        Proposal next;
        try
        {
            current = await FindAsync(id, ct);
            next = transition(current);
        }
        catch (DomainException)
        {
            // If the competing same-key command committed before this state read, replay it.
            if (await repository.FindReplayAsync(command, ct) is { } completed) return completed;
            throw;
        }
        return await repository.CommitAsync(command, current, next, ProposalAuditEntry.For(actor, current, next), ct);
    }
}
