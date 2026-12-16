using CotaFlow.Domain;

namespace CotaFlow.Application;

// An actor is obtained from the validated credential/token, never from the proposal body.
public enum ActorRole { Operator, Reviewer, Auditor }
public sealed record OperationActor(string Subject, ActorRole Role)
{
    public void Require(params ActorRole[] allowed)
    {
        if (string.IsNullOrWhiteSpace(Subject) || Subject.Length > 64 || !allowed.Contains(Role))
            throw new ApplicationForbiddenException();
    }
}

public sealed class ApplicationForbiddenException()
    : Exception("O papel do usuário não permite executar esta operação.") { }

public sealed class AccessToken(string token, int expiresIn)
{
    public string Token { get; } = token;
    public int ExpiresIn { get; } = expiresIn;
}
public interface ILoginUseCase
{
    AccessToken? Login(string? username, string? password);
}
public interface ICredentialVerifier
{
    OperationActor? Verify(string? username, string? password);
}
public interface IAccessTokenIssuer
{
    AccessToken Issue(OperationActor actor);
}
public sealed class LoginService(ICredentialVerifier verifier, IAccessTokenIssuer issuer) : ILoginUseCase
{
    public AccessToken? Login(string? username, string? password)
    {
        var actor = verifier.Verify(username, password);
        return actor is null ? null : issuer.Issue(actor);
    }
}

public enum AuditAction { Created, Submitted, Approved, Rejected }

public sealed record ProposalAuditEntry(
    Guid Id, Guid ProposalId, string ActorSubject, ActorRole ActorRole,
    AuditAction Action, ProposalStatus? FromStatus, ProposalStatus ToStatus,
    long ProposalVersion, DateTimeOffset OccurredAt)
{
    public static ProposalAuditEntry For(OperationActor actor, Proposal? previous, Proposal next)
    {
        var action = next.Status switch
        {
            ProposalStatus.Draft => AuditAction.Created,
            ProposalStatus.Submitted => AuditAction.Submitted,
            ProposalStatus.Approved => AuditAction.Approved,
            ProposalStatus.Rejected => AuditAction.Rejected,
            _ => throw new InvalidOperationException("Estado não reconhecido.")
        };
        actor.Require(action is AuditAction.Created or AuditAction.Submitted
            ? CotaFlow.Application.ActorRole.Operator : CotaFlow.Application.ActorRole.Reviewer);
        var entry = new ProposalAuditEntry(Guid.NewGuid(), next.Id, actor.Subject, actor.Role,
            action, previous?.Status, next.Status, next.Version, next.UpdatedAt);
        entry.ValidateFor(previous, next);
        return entry;
    }

    // Repositories also check the audit snapshot, so a mismatched entry cannot be persisted.
    public void ValidateFor(Proposal? previous, Proposal next)
    {
        var expected = (FromStatus, ToStatus, ProposalVersion, Action, ActorRole) switch
        {
            (null, ProposalStatus.Draft, 1, AuditAction.Created, CotaFlow.Application.ActorRole.Operator) => true,
            (ProposalStatus.Draft, ProposalStatus.Submitted, 2, AuditAction.Submitted, CotaFlow.Application.ActorRole.Operator) => true,
            (ProposalStatus.Submitted, ProposalStatus.Approved, 3, AuditAction.Approved, CotaFlow.Application.ActorRole.Reviewer) => true,
            (ProposalStatus.Submitted, ProposalStatus.Rejected, 3, AuditAction.Rejected, CotaFlow.Application.ActorRole.Reviewer) => true,
            _ => false
        };
        if (!expected || Id == Guid.Empty || ProposalId != next.Id || FromStatus != previous?.Status ||
            ToStatus != next.Status || ProposalVersion != next.Version || OccurredAt != next.UpdatedAt ||
            (previous is not null && previous.Id != next.Id) ||
            string.IsNullOrWhiteSpace(ActorSubject) || ActorSubject.Length > 64)
            throw new ArgumentException("Evento de auditoria incompatível com a proposta.");
    }
}
