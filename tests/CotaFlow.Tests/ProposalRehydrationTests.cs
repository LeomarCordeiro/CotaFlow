using CotaFlow.Domain;
using Xunit;

namespace CotaFlow.Tests;

public sealed class ProposalRehydrationTests
{
    [Fact]
    public void Rehydrate_preserves_identity_and_state()
    {
        var now = DateTimeOffset.UtcNow;
        var draft = Proposal.Create("G1", "A1", now);
        var existing = draft.Submit(now).Approve(now);
        var read = Proposal.Rehydrate(existing.Id, existing.GroupCode, existing.ApplicantCode,
            existing.Status, existing.RejectionReason, existing.CreatedAt, existing.UpdatedAt, existing.Version);
        Assert.Equal(existing.Id, read.Id);
        Assert.Equal(ProposalStatus.Approved, read.Status);
        Assert.Equal(3L, read.Version);
    }

    [Fact]
    public void Rehydrate_rejects_inconsistent_state_version()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<InvalidOperationException>(() => Proposal.Rehydrate(Guid.NewGuid(), "G1", "A1",
            ProposalStatus.Approved, null, now, now, 1));
    }
}
