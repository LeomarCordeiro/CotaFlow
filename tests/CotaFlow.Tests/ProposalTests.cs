using CotaFlow.Domain;
using Xunit;

namespace CotaFlow.Tests;

public sealed class ProposalTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    [Fact]
    public void Create_normalizes_codes_and_starts_as_draft()
    {
        var p = Proposal.Create(" grp-001 ", "demo_001", Now);
        Assert.Equal("GRP-001", p.GroupCode);
        Assert.Equal("DEMO_001", p.ApplicantCode);
        Assert.Equal(ProposalStatus.Draft, p.Status);
        Assert.Equal(1L, p.Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("INV ALID")]
    [InlineData("GRP/001")]
    public void Create_rejects_invalid_codes(string? groupCode) =>
        Assert.Equal(DomainError.Validation, Assert.Throws<DomainException>(
            () => Proposal.Create(groupCode, "DEMO-001", Now)).Error);

    [Fact]
    public void Valid_approval_path_preserves_previous_snapshots()
    {
        var draft = Proposal.Create("G1", "A1", Now);
        var submitted = draft.Submit(Now.AddMinutes(1));
        var approved = submitted.Approve(Now.AddMinutes(2));
        Assert.Equal(ProposalStatus.Draft, draft.Status);
        Assert.Equal(ProposalStatus.Submitted, submitted.Status);
        Assert.Equal(ProposalStatus.Approved, approved.Status);
        Assert.Equal(draft.Id, approved.Id);
        Assert.Equal(3L, approved.Version);
    }

    [Fact]
    public void Draft_cannot_be_approved_directly() =>
        Assert.Equal(DomainError.InvalidTransition, Assert.Throws<DomainException>(
            () => Proposal.Create("G1", "A1", Now).Approve(Now)).Error);

    [Fact]
    public void Rejection_requires_a_reason()
    {
        var submitted = Proposal.Create("G1", "A1", Now).Submit(Now);
        Assert.Equal(DomainError.Validation,
            Assert.Throws<DomainException>(() => submitted.Reject(" ", Now)).Error);
        var rejected = submitted.Reject("Documento fictício pendente", Now);
        Assert.Equal(ProposalStatus.Rejected, rejected.Status);
        Assert.Equal("Documento fictício pendente", rejected.RejectionReason);
        Assert.Throws<DomainException>(() => rejected.Approve(Now));
    }
}
