namespace CotaFlow.Domain;

public enum ProposalEventKind { Created, Submitted, Approved, Rejected }

/// <summary>A fact raised by a proposal change. It contains no applicant or actor data.</summary>
public sealed record ProposalEvent(Guid Id, Guid ProposalId, long ProposalVersion,
    ProposalEventKind Kind, DateTimeOffset OccurredAt);
