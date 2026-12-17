using CotaFlow.Domain;
using Xunit;

namespace CotaFlow.Tests;

public sealed class ProposalEventTests
{
    [Fact]
    public void Emit_one_event_for_each_domain_change()
    {
        var now = DateTimeOffset.UnixEpoch;
        var draft = Proposal.Create("G1", "C1", now);
        var submitted = draft.Submit(now.AddMinutes(1));
        var approved = submitted.Approve(now.AddMinutes(2));
        var rejected = submitted.Reject("Documento pendente", now.AddMinutes(2));
        var proposals = new[] { draft, submitted, approved, rejected };
        var kinds = new[] { ProposalEventKind.Created, ProposalEventKind.Submitted,
            ProposalEventKind.Approved, ProposalEventKind.Rejected };

        var ids = new HashSet<Guid>();
        for (var i = 0; i < proposals.Length; i++)
        {
            var proposal = proposals[i];
            var change = Assert.IsType<ProposalEvent>(proposal.Change);
            Assert.Equal(kinds[i], change.Kind);
            Assert.Equal(draft.Id, change.ProposalId);
            Assert.Equal(proposal.Version, change.ProposalVersion);
            Assert.Equal(proposal.UpdatedAt, change.OccurredAt);
            Assert.NotEqual(Guid.Empty, change.Id);
            Assert.True(ids.Add(change.Id));
        }
    }

    [Fact]
    public void Rehydration_does_not_emit_an_event()
    {
        var now = DateTimeOffset.UnixEpoch;
        var existing = Proposal.Rehydrate(Guid.NewGuid(), "G1", "C1", ProposalStatus.Draft, null, now, now, 1);

        Assert.Null(existing.Change);
        Assert.Equal(ProposalEventKind.Submitted, existing.Submit(now.AddMinutes(1)).Change?.Kind);
    }
}
