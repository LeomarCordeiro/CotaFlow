using CotaFlow.Domain;

namespace CotaFlow.Api;

public sealed record CreateProposalRequest(string? GroupCode, string? ApplicantCode);
public sealed record RejectProposalRequest(string? Reason);

public sealed record ProposalResponse(Guid Id, string GroupCode, string ApplicantCode,
    string Status, string? RejectionReason, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, long Version)
{
    public static ProposalResponse From(Proposal proposal) =>
        new(proposal.Id, proposal.GroupCode, proposal.ApplicantCode,
            proposal.Status.ToString(), proposal.RejectionReason, proposal.CreatedAt,
            proposal.UpdatedAt, proposal.Version);
}

public sealed class LoginRequest
{
    public string? Username { get; init; }
    public string? Password { get; init; }
}
